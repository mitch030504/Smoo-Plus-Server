using System.Buffers;
using System.Net;
using System.Net.Sockets;
using Server.AviscribeApi;
using Shared;
using Shared.Packet;
using Shared.Packet.Packets;

namespace Server;

public class Server
{
    // Other threads go through this list at any time, so it is never changed, only replaced (under _clientsLock)
    public IReadOnlyList<Client> Clients { get; private set; } = [];
    private readonly object _clientsLock = new ();
    private const int MaxPacketSize = 0x100; // the mod's own limit: older clients disconnect when they get a larger one
    public IEnumerable<Client> ClientsConnected => Clients.Where(client => client.Metadata.ContainsKey("lastGamePacket") && client.Connected);
    public readonly Logger Logger = new ("Server");
    private readonly MemoryPool<byte> _memoryPool = MemoryPool<byte>.Shared;
    public Func<Client, IPacket, bool>? PacketHandler = null!;
    public event Action<Client, ConnectPacket> ClientJoined = null!;
    private readonly AviscribeApiHost _aviscribeApi = new();

    public async Task Listen(CancellationToken? token = null)
    {
        var cancellationToken = token ?? CancellationToken.None;
        await _aviscribeApi.InitializeAsync(cancellationToken);
#pragma warning disable CS4014
        _aviscribeApi.RunMaintenanceAsync(cancellationToken)
            .ContinueWith(x => { if (x.Exception != null) Logger.Error(x.Exception.ToString()); });
#pragma warning restore CS4014

        Socket serverSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        serverSocket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        serverSocket.Bind(new IPEndPoint(IPAddress.Parse(Settings.Server.Address), Settings.Server.Port));
        serverSocket.Listen();

        Logger.Info($"Listening on {serverSocket.LocalEndPoint}");

        try
        {
            while (true)
            {
                Socket socket = token.HasValue ? await serverSocket.AcceptAsync(token.Value) : await serverSocket.AcceptAsync();
                socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.NoDelay, true);

                // start sub thread to handle client
                try
                {
#pragma warning disable CS4014
                    Task.Run(() => HandleSocket(socket, cancellationToken), cancellationToken)
                        .ContinueWith(x => { if (x.Exception != null) { Logger.Error(x.Exception.ToString()); } });
#pragma warning restore CS4014
                }
                catch (Exception e)
                {
                    Logger.Error($"Error occured while setting up socket handler? {e}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // ignore the exception, it's just for closing the server

            Logger.Info("Server closing");

            try
            {
                serverSocket.Shutdown(SocketShutdown.Both);
            }
            catch
            {
                // ignored
            }
            finally
            {
                serverSocket.Close();
            }

            Logger.Info("Server closed");
            Console.WriteLine("\n\n\n"); //for the sake of the restart command.
        }
    }

    public static void FillPacket<T>(PacketHeader header, T packet, Memory<byte> memory) where T : struct, IPacket
    {
        Span<byte> data = memory.Span;

        header.Serialize(data[..Constants.HeaderSize]);
        packet.Serialize(data[Constants.HeaderSize..]);
    }

    // broadcast packets to all clients
    public delegate void PacketReplacer<in T>(Client from, Client to, T value); // replacer must send

    public void BroadcastReplace<T>(T packet, Client sender, PacketReplacer<T> packetReplacer) where T : struct, IPacket
    {
        foreach (var client in Clients.Where(c => c is { Connected: true, Ignored: false } && sender.Id != c.Id))
        {
            packetReplacer(sender, client, packet);
        }
    }

    public async Task Broadcast<T>(T packet, Client sender) where T : struct, IPacket
    {
        IMemoryOwner<byte> memory = _memoryPool.RentZero(Constants.HeaderSize + packet.Size);
        PacketHeader header = new PacketHeader
        {
            Id = sender.Id,
            Type = Constants.PacketMap[typeof(T)].Type,
            PacketSize = packet.Size,
        };
        FillPacket(header, packet, memory.Memory);
        await Broadcast(memory, sender);
    }

    public Task Broadcast<T>(T packet) where T : struct, IPacket
    {
        return Task.WhenAll(Clients.Where(c => c is {Connected:true,Ignored:false}).Select(async client =>
        {
            IMemoryOwner<byte> memory = MemoryPool<byte>.Shared.RentZero(Constants.HeaderSize + packet.Size);
            PacketHeader header = new PacketHeader
            {
                Id = client.Id,
                Type = Constants.PacketMap[typeof(T)].Type,
                PacketSize = packet.Size,
            };
            FillPacket(header, packet, memory.Memory);
            await client.Send(memory.Memory, client);
            memory.Dispose();
        }));
    }

    /// <summary>
    ///     Takes ownership of data and disposes once done.
    /// </summary>
    /// <param name="data">Memory owner to dispose once done</param>
    /// <param name="sender">Optional sender to not broadcast data to</param>
    public async Task Broadcast(IMemoryOwner<byte> data, Client? sender = null)
    {
            var memory = data.Memory;
            await Task.WhenAll(Clients.Where(c => c is { Connected: true, Ignored: false } && c != sender).Select(client => client.Send(memory, sender)));
            data.Dispose();
    }

    /// <summary>
    ///     Broadcasts memory whose memory shouldn't be disposed, should only be fired by server code.
    /// </summary>
    /// <param name="data">Memory to send to the clients</param>
    /// <param name="sender">Optional sender to not broadcast data to</param>
    public async Task Broadcast(Memory<byte> data, Client? sender = null)
    {
        await Task.WhenAll(Clients.Where(c => c is { Connected: true, Ignored: false } && c != sender).Select(client => client.Send(data, sender)));
    }

    public Client? FindExistingClient(Guid id)
    {
        return Clients.FirstOrDefault(client => client.Id == id);
    }


    private async Task HandleSocket(Socket socket, CancellationToken cancellationToken)
    {
        Client? client = null;
        var remote = socket.RemoteEndPoint;
        IMemoryOwner<byte> memory = null!;

        bool first = true;
        try
        {
            while (true)
            {
                memory = _memoryPool.Rent(Constants.HeaderSize);

                async Task<bool> Read(Memory<byte> readMem, int readSize, int readOffset)
                {
                    readSize += readOffset;
                    while (readOffset < readSize)
                    {
                        int size = await socket.ReceiveAsync(
                            readMem[readOffset..readSize],
                            SocketFlags.None,
                            cancellationToken);
                        if (size == 0)
                        {
                            // treat it as a disconnect and exit
                            Logger.Info($"Socket {remote} disconnected.");
                            if (socket.Connected) await socket.DisconnectAsync(false);
                            return false;
                        }

                        readOffset += size;
                    }

                    return true;
                }
                // if blank data, close socket
                if (!await Read(memory.Memory, Constants.HeaderSize, 0)) { break; }

                if (first && AviscribeApiHost.MatchesPrefix(
                        memory.Memory.Span[..Constants.HeaderSize]))
                {
                    memory.Dispose();
                    memory = null!;
                    await _aviscribeApi.HandleAsync(socket, cancellationToken);
                    goto close;
                }

                PacketHeader header = GetHeader(memory.Memory.Span);
                
                // if API Request, close socket after request is handled
                if (first && await JsonApi.JsonApi.HandleApiRequest(this, socket, header, memory)) { goto close; } 
                
                if (first) Logger.Warn($"Accepted connection for client {socket.RemoteEndPoint}");
                
                int packetSize = header.PacketSize;
                if (packetSize is < 0 or > MaxPacketSize)
                {
                    throw new Exception($"Invalid size {packetSize} of a {header.Type} packet ({remote})");
                }
                
                Range packetRange = Constants.HeaderSize..(Constants.HeaderSize + packetSize);
                if (packetSize > 0)
                {
                    // resize memory to fit entire packet
                    IMemoryOwner<byte> memTemp = memory; // header to copy to new memory
                    memory = _memoryPool.Rent(Constants.HeaderSize + packetSize);
                    memTemp.Memory.Span[..Constants.HeaderSize].CopyTo(memory.Memory.Span[..Constants.HeaderSize]);
                    memTemp.Dispose();
                    
                    //read rest of packet
                    if (!await Read(memory.Memory, packetSize, Constants.HeaderSize)) { break; }
                }

                // connection initialization
                if (first)
                {
                    first = false; // only do this once
                    client = new Client(socket) { Server = this };

                    // first client packet has to be the client init
                    if (header.Type != PacketType.PlayerConnect)
                    {
                        throw new Exception($"First packet was not init, instead it was {header.Type} ({remote})");
                    }

                    ConnectPacket connect = new ConnectPacket();
                    connect.Deserialize(memory.Memory.Span[packetRange]);

                    client.Id = header.Id;
                    client.Name = connect.ClientName;
                    client.IsGame141 = Handshake.IsGame141(connect.MaxPlayers);
                    bool isRecomp = client.IsRecomp = Handshake.IsRecomp(connect.MaxPlayers);

                    // is the IPv4 address banned?
                    bool banned = BanLists.Enabled &&
                                  (BanLists.IsIPv4Banned(((IPEndPoint)socket.RemoteEndPoint!).Address) ||
                                   BanLists.IsProfileBanned(client.Id));
                    // is the server full?
                    bool isServerFull = Clients.Count(x => x.Connected && x.Id != client.Id) >= Settings.Server.MaxPlayers;
                    
                    if (banned) Logger.Warn($"Ignoring banned player {client.Name} ({client.Id}/{remote})");
                    else if (isServerFull) client.Logger.Error($"Ignoring player {client.Name} ({client.Id}/{remote}) as server reached max players of {Settings.Server.MaxPlayers}");
                    

                    client.Banned = banned;
                    client.Ignored = banned || isServerFull;
    
                    // send server init (required to crash ignored players later)
                    await client.Send(new InitPacket
                    {
                        MaxPlayers = (client.Ignored ? (ushort)1 : Settings.Server.MaxPlayers),
                        Features = isRecomp ? Handshake.Features : null,
                    });

                    // don't init or announce an ignored client to other players any further
                    if (client.Ignored)
                    {
                        memory.Dispose();
                        continue;
                    }

                    bool wasFirst = connect.ConnectionType == ConnectPacket.ConnectionTypes.FirstConnection;

                    // add client to the set of connected players
                    lock (_clientsLock)
                    {
                        // is the server full? (check again, to prevent race conditions)
                        isServerFull = Clients.Count(x => x.Connected && x.Id != client.Id) >= Settings.Server.MaxPlayers;
                        if (isServerFull)
                        {
                            client.Logger.Error($"Ignoring player {client.Name} ({client.Id}/{remote}) as server reached max players of {Settings.Server.MaxPlayers}");
                            client.Ignored = true;
                            _ = client.Send(new InitPacket { MaxPlayers = 1, Features = isRecomp ? Handshake.Features : null });
                            memory.Dispose();
                            continue;
                        }

                        // detect and handle reconnections
                        bool isClientNew = true;
                        switch (connect.ConnectionType)
                        {
                            case ConnectPacket.ConnectionTypes.FirstConnection:
                            case ConnectPacket.ConnectionTypes.Reconnecting: {
                                    if (FindExistingClient(client.Id) is { } oldClient) {
                                        isClientNew = false;
                                        client = new Client(oldClient, socket) { IsGame141 = client.IsGame141, IsRecomp = client.IsRecomp };
                                        client.Name = connect.ClientName;
                                        Clients = [..Clients.Where(c => c.Id != client.Id), client];
                                        if (oldClient.Connected)
                                        {
                                            oldClient.Logger.Info($"Disconnecting already connected client {oldClient.Socket?.RemoteEndPoint} for {client.Socket?.RemoteEndPoint}");
                                            oldClient.Dispose();
                                        }
                                    }
                                    else {
                                        connect.ConnectionType = ConnectPacket.ConnectionTypes.FirstConnection;
                                    }

                                    break;
                                }
                            default: {
                                    throw new Exception($"Invalid connection type {connect.ConnectionType} for {client.Name} ({client.Id}/{remote})");
                                }
                        }

                        client.Connected = true;

                        if (isClientNew)
                        {
                            // do any cleanup required when it comes to new clients

                            ClientJoined?.Invoke(client, connect);
                            Clients = [..Clients, client];
                        }
                        // a known client reconnects, but with a new first connection (e.g. after a restart)
                        else if (wasFirst)
                        {
                            client.CleanMetadataOnNewConnection();
                        }
                    }

                    // for all other clients that are already connected
                    List<Client> otherConnectedPlayers = Clients.Where(c => c.Id != client.Id && c is {Connected:true,Socket: not null}).ToList();
                    await Parallel.ForEachAsync(otherConnectedPlayers, async (other, _) =>
                    {
                        IMemoryOwner<byte> tempBuffer = MemoryPool<byte>.Shared.RentZero(Constants.HeaderSize + connect.Size);

                        // make the other client known to the new client
                        PacketHeader connectHeader = new PacketHeader
                        {
                            Id = other.Id,
                            Type = PacketType.PlayerConnect,
                            PacketSize = connect.Size,
                        };
                        connectHeader.Serialize(tempBuffer.Memory.Span[..Constants.HeaderSize]);
                        ConnectPacket connectPacket = new ConnectPacket
                        {
                            ConnectionType = ConnectPacket.ConnectionTypes.FirstConnection, // doesn't matter what it is
                            MaxPlayers = Settings.Server.MaxPlayers,
                            ClientName = other.Name,
                        };
                        connectPacket.Serialize(tempBuffer.Memory.Span[Constants.HeaderSize..]);
                        await client.Send(tempBuffer.Memory[..(Constants.HeaderSize + connect.Size)], null);

                        // tell the new client what costume the other client has
                        if (other.CurrentCostume.HasValue)
                        {
                            await client.Send(other.CurrentCostume.Value, other);
                        }

                        tempBuffer.Dispose();

                        // make the other client reset their puppet cache for this new client, if it is a new connection (after restart)
                        if (wasFirst)
                        {
                            await SendEmptyPackets(client, other);
                        }
                    });

                    Logger.Info($"Client {client.Name} ({client.Id}/{remote}) connected.");

                    // send missing or outdated packets from others to the new client
                    await ResendPackets(client);
                }
                else if (header.Id != client!.Id && client.Id != Guid.Empty)
                {
                    throw new Exception($"Client {client.Name} sent packet with invalid client id {header.Id} instead of {client.Id}");
                }

                try
                {
                    // parse the packet (a type we don't know, from a newer or older mod, is only passed on)
                    if (Constants.PacketIdMap.TryGetValue(header.Type, out Type? type))
                    {
                        IPacket packet = (IPacket)Activator.CreateInstance(type)!;
                        if (packetSize < packet.Size)
                        {
                            client.Logger.Warn($"Dropped a {header.Type} packet of {packetSize} bytes, it needs {packet.Size}");
                            memory.Dispose();
                            continue;
                        }
                        packet.Deserialize(memory.Memory.Span[packetRange]);

                        // others get the name as we read it, not as it was sent
                        if (packet is ConnectPacket) packet.Serialize(memory.Memory.Span[packetRange]);

                        // process the packet
                        if (PacketHandler?.Invoke(client, packet) is false)
                        {
                            // don't broadcast the packet to everyone
                            memory.Dispose();
                            continue;
                        }

                        // not everyone has every outfit
                        if (packet is CostumePacket costume)
                        {
                            BroadcastReplace(costume, client, (from, to, value) => _ = to.Send(value, from));
                            memory.Dispose();
                            continue;
                        }
                    }
                    else if (client.Ignored)
                    {
                        memory.Dispose();
                        continue;
                    }
                }
                catch (Exception e)
                {
                    client.Logger.Error($"Dropped a {header.Type} packet: {e}");
                    memory.Dispose();
                    continue;
                }

#pragma warning disable CS4014
                // broadcast the packet to everyone
                Broadcast(memory, client)
                    .ContinueWith(x => { if (x.Exception != null) { Logger.Error(x.Exception.ToString()); } });
#pragma warning restore CS4014
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            memory?.Dispose();
        }
        catch (Exception e)
        {
            if (e is SocketException { SocketErrorCode: SocketError.ConnectionReset })
            {
                (client?.Logger ?? Logger).Info($"Disconnected from the server: Connection reset");
            }
            else
            {
                (client?.Logger ?? Logger).Error($"Disconnecting due to exception: {e}");
                if (socket.Connected)
                {
#pragma warning disable CS4014
                    Task.Run(() => socket.DisconnectAsync(false))
                        .ContinueWith(x => { if (x.Exception != null) { Logger.Error(x.Exception.ToString()); } });
#pragma warning restore CS4014
                }
            }

            memory?.Dispose();
        }

        // client disconnected
        if (client is not null && client.Name != "Unknown User" && client.Id != Guid.Empty)
        {
            Logger.Info($"Client {remote} ({client.Name}/{client.Id}) disconnected from the server");
        }
        else
        {
            Logger.Info($"Client {remote} disconnected from the server");
        }
        
        close:
        if (client is null)
        {
            memory?.Dispose();
            socket.Dispose();
            return;
        }

        bool wasConnected = client.Connected;
        client.Connected = false;
        try
        {
            client.Dispose();
        }
        catch { /*lol*/ }

#pragma warning disable CS4014
        if (wasConnected)
        {
            Task.Run(() => Broadcast(new DisconnectPacket(), client))
                .ContinueWith(x => { if (x.Exception != null) { Logger.Error(x.Exception.ToString()); } });
        }
#pragma warning restore CS4014
    }

    private async Task ResendPackets(Client client)
    {
        async Task TrySendPack<T>(Client other, T? packet) where T : struct, IPacket
        {
            if (packet == null) { return; }
            try
            {
                await client.Send((T)packet, other);
            }
            catch
            {
                // lol who gives a fuck
            }
        }
        
        async Task TrySendMeta<T>(Client other, string packetType) where T : struct, IPacket
        {
            if (other.Metadata.TryGetValue(packetType, out var value))
            {
                await TrySendPack<T>(other, (T)value!);
            }
        }
        
        await Parallel.ForEachAsync(this.ClientsConnected, async (other, _) =>
        {
            if (client.Id == other.Id) { return; }
            await TrySendMeta<CostumePacket>(other, "lastCostumePacket");
            await TrySendMeta<CapturePacket>(other, "lastCapturePacket");
            await TrySendPack(other, other.GetTagPacket());
            await TrySendMeta<GamePacket>(other, "lastGamePacket");
            await TrySendMeta<PlayerPacket>(other, "lastPlayerPacket");
        });
    }

    private static async Task SendEmptyPackets(Client client, Client other)
    {
        await other.Send(new TagPacket
        {
            GameMode = GameMode.Legacy,
            UpdateType = TagPacket.TagUpdate.Both,
            IsIt = false,
            Seconds = 0,
            Minutes = 0,
        }, client);
        await other.Send(new CapturePacket
        {
            ModelName = "",
        }, client);
    }

    private static PacketHeader GetHeader(Span<byte> data)
    {
        //no need to error check, the client will disconnect when the packet is invalid :)
        PacketHeader header = new PacketHeader();
        header.Deserialize(data);
        return header;
    }
}
