namespace Shared;

/// <summary>
///     How the recomp's client and this server recognise each other (the client's side: include/server/Handshake.h).
///     The client puts 0x5EPG in the connect packet's MaxPlayers, which nothing else reads: P = protocol version,
///     G = game version. Only such a client gets the longer init packet; every other client gets the usual one.
/// </summary>
public static class Handshake
{
    private const ushort Marker = 0x5E00;
    private const ushort Protocol = 1;

    public const ushort ServerHello = Marker | (Protocol << 4);

    [Flags]
    public enum Feature : uint
    {
        Game141 = 1 << 0, // content that only exists in game 1.4.1 is relayed (and replaced for 1.0.0 players)
    }

    public const Feature Features = Feature.Game141;

    public static bool IsRecomp(ushort hello) => (hello & 0xff00) == Marker;

    // 1 and up; anything that doesn't say so is a 1.0.0 game
    public static bool IsGame141(ushort hello) => IsRecomp(hello) && (hello & 0xf) >= 1;
}
