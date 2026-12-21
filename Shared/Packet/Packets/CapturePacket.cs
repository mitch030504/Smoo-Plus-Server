using System.Runtime.InteropServices;
using System.Text;

namespace Shared.Packet.Packets;

[Packet(PacketType.CaptureInf)]
public struct CapturePacket() : IPacket
{
    public string ModelName = string.Empty;

    public short Size => Constants.CostumeNameSize;
    public void Serialize(Span<byte> data)
    {
        data[..Constants.CostumeNameSize].WriteText(ModelName);
    }

    public void Deserialize(ReadOnlySpan<byte> data)
    {
        ModelName = Encoding.UTF8.GetString(data[..Constants.CostumeNameSize]).TrimNullTerm();
    }

}