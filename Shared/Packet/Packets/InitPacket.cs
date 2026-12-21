using System.Runtime.InteropServices;
using System.Text;

namespace Shared.Packet.Packets;

[Packet(PacketType.ClientInit)]
public struct InitPacket() : IPacket
{
    public ushort MaxPlayers = 8;
    public Handshake.Feature? Features = null; // only for clients that know it (Handshake.cs)

    public short Size => (short)(Features.HasValue ? 8 : sizeof(ushort));

    public void Serialize(Span<byte> data)
    {
        MemoryMarshal.Write(data, in MaxPlayers);
        if (Features is { } features)
        {
            MemoryMarshal.Write(data[2..], Handshake.ServerHello);
            MemoryMarshal.Write(data[4..], in features);
        }
    }

    public void Deserialize(ReadOnlySpan<byte> data)
    {
        MaxPlayers = MemoryMarshal.Read<ushort>(data);
    }
}
