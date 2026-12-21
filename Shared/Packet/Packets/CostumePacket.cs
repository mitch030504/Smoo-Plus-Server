using System;
using System.Text;

namespace Shared.Packet.Packets;

[Packet(PacketType.CostumeInf)]
public struct CostumePacket() : IPacket
{
    
    public string BodyName = string.Empty;  
    public string CapName = string.Empty;   

    // The outfits that game 1.4.1 adds; everything else that is sent (moons, checkpoints, captures) is the same in both
    private static readonly HashSet<string> Only141 =
    [
        "MarioArmorWestern", "MarioBandman", "MarioBatter", "MarioConductor", "MarioDot3d", "MarioHariet", "MarioRacer",
        "MarioRango", "MarioSanta", "MarioSatellite", "MarioSpewart", "MarioSunshine", "MarioTopper", "MarioZombie",
    ];

    public CostumePacket ForGame100() => new()
    {
        BodyName = Only141.Contains(BodyName) ? "Mario" : BodyName,
        CapName = Only141.Contains(CapName) ? "Mario" : CapName,
    };

    public short Size => Constants.CostumeNameSize * 2;

    public void Serialize(Span<byte> data)
    {
        data[..Constants.CostumeNameSize].WriteText(BodyName ?? "");
        data[Constants.CostumeNameSize..(Constants.CostumeNameSize * 2)].WriteText(CapName ?? "");
    }

    public void Deserialize(ReadOnlySpan<byte> data)
    {
        BodyName = Encoding.UTF8.GetString(data.Slice(0, Constants.CostumeNameSize)).TrimNullTerm();
        CapName = Encoding.UTF8.GetString(data.Slice(Constants.CostumeNameSize, Constants.CostumeNameSize)).TrimNullTerm();
    }
}
