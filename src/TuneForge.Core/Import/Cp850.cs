namespace TuneForge.Core.Import;

/// <summary>
/// Decodes ASAM/ASAP2DAM text, which Bosch tools write in DOS code page 850 (German umlauts, ss, degrees).
/// .NET only ships that code page with an add-on package, so the high half is a table instead. Byte 0xB0 is read as
/// the degree sign (as the reference tools do), not CP850's light-shade block.
/// </summary>
internal static class Cp850
{
    private const string High = "ÇüéâäàåçêëèïîìÄÅÉæÆôöòûùÿÖÜø£Ø×ƒáíóúñÑªº¿®¬½¼¡«»°▒▓│┤ÁÂÀ©╣║╗╝¢¥┐└┴┬├─┼ãÃ╚╔╩╦╠═╬¤ðÐÊËÈıÍÎÏ┘┌█▄¦Ì▀ÓßÔÒõÕµþÞÚÛÙýÝ¯´­±‗¾¶§÷¸°¨·¹³²■ ";

    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[bytes.Length];
        for (int i = 0; i < bytes.Length; i++)
            chars[i] = bytes[i] < 0x80 ? (char)bytes[i] : High[bytes[i] - 0x80];
        return new string(chars);
    }
}
