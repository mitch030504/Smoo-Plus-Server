using System.Runtime.InteropServices;
using System.Text;

namespace Shared.Packet.Packets;

[Packet(PacketType.PlayerConnect)]
public struct ConnectPacket() : IPacket
{
    public ConnectionTypes ConnectionType = ConnectionTypes.FirstConnection;
    public ushort MaxPlayers = 0;
    public string ClientName = "?????";

    public short Size => 6 + Constants.CostumeNameSize;

    public void Serialize(Span<byte> data)
    {
        MemoryMarshal.Write(data, in ConnectionType);
        MemoryMarshal.Write(data[4..], in MaxPlayers);
        data[6..(6 + Constants.CostumeNameSize)].Clear();
        data[6..(6 + Constants.CostumeNameSize)].WriteText(ClientName);
    }

    public void Deserialize(ReadOnlySpan<byte> data)
    {
        ConnectionType = MemoryMarshal.Read<ConnectionTypes>(data);
        MaxPlayers = MemoryMarshal.Read<ushort>(data[4..]);
        string name = Encoding.UTF8.GetString(data[6..(6 + Constants.CostumeNameSize)]).TrimNullTerm();
        // the game takes 0x0E and 0x0F in its texts as commands: a name with one crashes everyone who sees it
        // (its characters are 16 bits, so it cuts others to that)
        ClientName = string.Concat(name.Select(c => char.IsControl(c) || char.IsSurrogate(c) ? '?' : c));
    }

    public enum ConnectionTypes
    {
        FirstConnection,
        Reconnecting
    }
}