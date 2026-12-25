using System.Text;

namespace Inkpact.Api.Pages;

/// <summary>
/// The icon of a page: one emoji, or none. What counts as one is the grammar of Unicode's emoji standard (UTS #51), not the list of
/// the emoji that exist: a picture with an optional skin tone, a few of those joined into one (a family), a flag, or a keycap. An emoji
/// that is newer than this server is an icon too, as Unicode has set its places aside, and text never is.
/// </summary>
public static class PageIcon
{
    /// <summary>The longest icon, in UTF-16 units: the longest emoji of today (a couple with two skin tones) is 15.</summary>
    public const int MaxLength = 32;

    private const int Joiner = 0x200D;
    private const int EmojiStyle = 0xFE0F;
    private const int KeycapMark = 0x20E3;

    /// <summary>
    /// The icon as it is kept, or null when <paramref name="value"/> is not one emoji. White space around it goes. A lone sign that is also a
    /// character of text (a heart, a plane) gets the mark that shows it in colour, so that both ways to write it are one icon.
    /// </summary>
    public static string? Clean(string? value)
    {
        var icon = value?.Trim() ?? "";
        if (icon.Length is 0 or > MaxLength)
        {
            return null;
        }

        var runes = icon.EnumerateRunes().Select(rune => rune.Value).ToArray();
        if (!IsFlag(runes) && !IsKeycap(runes) && !IsPicture(runes))
        {
            return null;
        }

        return runes is [< 0x10000] ? icon + (char)EmojiStyle : icon;
    }

    /// <summary>Two letters of a country.</summary>
    private static bool IsFlag(int[] runes) => runes is [>= 0x1F1E6 and <= 0x1F1FF, >= 0x1F1E6 and <= 0x1F1FF];

    private static bool IsKeycap(int[] runes) => runes is [(>= '0' and <= '9') or '#' or '*', EmojiStyle, KeycapMark];

    /// <summary>One or more pictures with a joiner between them, each with at most a skin tone, the colour mark, or the letters of a region's flag.</summary>
    private static bool IsPicture(int[] runes)
    {
        var at = 0;
        while (at < runes.Length && IsPictographic(runes[at]))
        {
            at++;
            if (at < runes.Length && runes[at] is EmojiStyle or (>= 0x1F3FB and <= 0x1F3FF))
            {
                at++;
            }
            else if (at < runes.Length && IsTag(runes[at]))
            {
                while (at < runes.Length && IsTag(runes[at]))
                {
                    at++;
                }

                // The end of the tags.
                if (at == runes.Length || runes[at++] != 0xE007F)
                {
                    return false;
                }
            }

            if (at == runes.Length)
            {
                return true;
            }

            if (runes[at++] != Joiner)
            {
                return false;
            }
        }

        return false;
    }

    private static bool IsTag(int rune) => rune is >= 0xE0020 and <= 0xE007E;

    private static bool IsPictographic(int rune)
    {
        var (low, high) = (0, Pictographic.Length - 1);
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var (first, last) = Pictographic[middle];
            if (rune < first)
            {
                high = middle - 1;
            }
            else if (rune > last)
            {
                low = middle + 1;
            }
            else
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The characters with the property Extended_Pictographic in Unicode 17, sorted; .NET does not have it. Made with JavaScript's
    /// <c>\p{Extended_Pictographic}</c>. It holds the places for emoji that do not exist yet, so a new version of Unicode changes nothing.
    /// </summary>
    private static readonly (int First, int Last)[] Pictographic =
    [
        (0xA9, 0xA9), (0xAE, 0xAE), (0x203C, 0x203C), (0x2049, 0x2049), (0x2122, 0x2122), (0x2139, 0x2139),
        (0x2194, 0x2199), (0x21A9, 0x21AA), (0x231A, 0x231B), (0x2328, 0x2328), (0x23CF, 0x23CF), (0x23E9, 0x23F3),
        (0x23F8, 0x23FA), (0x24C2, 0x24C2), (0x25AA, 0x25AB), (0x25B6, 0x25B6), (0x25C0, 0x25C0), (0x25FB, 0x25FE),
        (0x2600, 0x2604), (0x260E, 0x260E), (0x2611, 0x2611), (0x2614, 0x2615), (0x2618, 0x2618), (0x261D, 0x261D),
        (0x2620, 0x2620), (0x2622, 0x2623), (0x2626, 0x2626), (0x262A, 0x262A), (0x262E, 0x262F), (0x2638, 0x263A),
        (0x2640, 0x2640), (0x2642, 0x2642), (0x2648, 0x2653), (0x265F, 0x2660), (0x2663, 0x2663), (0x2665, 0x2666),
        (0x2668, 0x2668), (0x267B, 0x267B), (0x267E, 0x267F), (0x2692, 0x2697), (0x2699, 0x2699), (0x269B, 0x269C),
        (0x26A0, 0x26A1), (0x26A7, 0x26A7), (0x26AA, 0x26AB), (0x26B0, 0x26B1), (0x26BD, 0x26BE), (0x26C4, 0x26C5),
        (0x26C8, 0x26C8), (0x26CE, 0x26CF), (0x26D1, 0x26D1), (0x26D3, 0x26D4), (0x26E9, 0x26EA), (0x26F0, 0x26F5),
        (0x26F7, 0x26FA), (0x26FD, 0x26FD), (0x2702, 0x2702), (0x2705, 0x2705), (0x2708, 0x270D), (0x270F, 0x270F),
        (0x2712, 0x2712), (0x2714, 0x2714), (0x2716, 0x2716), (0x271D, 0x271D), (0x2721, 0x2721), (0x2728, 0x2728),
        (0x2733, 0x2734), (0x2744, 0x2744), (0x2747, 0x2747), (0x274C, 0x274C), (0x274E, 0x274E), (0x2753, 0x2755),
        (0x2757, 0x2757), (0x2763, 0x2764), (0x2795, 0x2797), (0x27A1, 0x27A1), (0x27B0, 0x27B0), (0x27BF, 0x27BF),
        (0x2934, 0x2935), (0x2B05, 0x2B07), (0x2B1B, 0x2B1C), (0x2B50, 0x2B50), (0x2B55, 0x2B55), (0x3030, 0x3030),
        (0x303D, 0x303D), (0x3297, 0x3297), (0x3299, 0x3299), (0x1F004, 0x1F004), (0x1F02C, 0x1F02F), (0x1F094, 0x1F09F),
        (0x1F0AF, 0x1F0B0), (0x1F0C0, 0x1F0C0), (0x1F0CF, 0x1F0D0), (0x1F0F6, 0x1F0FF), (0x1F170, 0x1F171), (0x1F17E, 0x1F17F),
        (0x1F18E, 0x1F18E), (0x1F191, 0x1F19A), (0x1F1AE, 0x1F1E5), (0x1F201, 0x1F20F), (0x1F21A, 0x1F21A), (0x1F22F, 0x1F22F),
        (0x1F232, 0x1F23A), (0x1F23C, 0x1F23F), (0x1F249, 0x1F25F), (0x1F266, 0x1F321), (0x1F324, 0x1F393), (0x1F396, 0x1F397),
        (0x1F399, 0x1F39B), (0x1F39E, 0x1F3F0), (0x1F3F3, 0x1F3F5), (0x1F3F7, 0x1F3FA), (0x1F400, 0x1F4FD), (0x1F4FF, 0x1F53D),
        (0x1F549, 0x1F54E), (0x1F550, 0x1F567), (0x1F56F, 0x1F570), (0x1F573, 0x1F57A), (0x1F587, 0x1F587), (0x1F58A, 0x1F58D),
        (0x1F590, 0x1F590), (0x1F595, 0x1F596), (0x1F5A4, 0x1F5A5), (0x1F5A8, 0x1F5A8), (0x1F5B1, 0x1F5B2), (0x1F5BC, 0x1F5BC),
        (0x1F5C2, 0x1F5C4), (0x1F5D1, 0x1F5D3), (0x1F5DC, 0x1F5DE), (0x1F5E1, 0x1F5E1), (0x1F5E3, 0x1F5E3), (0x1F5E8, 0x1F5E8),
        (0x1F5EF, 0x1F5EF), (0x1F5F3, 0x1F5F3), (0x1F5FA, 0x1F64F), (0x1F680, 0x1F6C5), (0x1F6CB, 0x1F6D2), (0x1F6D5, 0x1F6E5),
        (0x1F6E9, 0x1F6E9), (0x1F6EB, 0x1F6F0), (0x1F6F3, 0x1F6FF), (0x1F7DA, 0x1F7FF), (0x1F80C, 0x1F80F), (0x1F848, 0x1F84F),
        (0x1F85A, 0x1F85F), (0x1F888, 0x1F88F), (0x1F8AE, 0x1F8AF), (0x1F8BC, 0x1F8BF), (0x1F8C2, 0x1F8CF), (0x1F8D9, 0x1F8FF),
        (0x1F90C, 0x1F93A), (0x1F93C, 0x1F945), (0x1F947, 0x1F9FF), (0x1FA58, 0x1FA5F), (0x1FA6E, 0x1FAFF), (0x1FC00, 0x1FFFD),
    ];
}
