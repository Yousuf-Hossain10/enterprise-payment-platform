using System.Globalization;
using System.Text;

namespace Audit.Application;

/// <summary>
/// Opaque pagination cursor: the Sequence of the last row of the previous page, base64url
/// encoded. Opaque on purpose - clients must treat it as a token, which leaves room to
/// change what it contains without breaking them.
/// </summary>
public static class AuditCursor
{
    public static string Encode(long sequence)
    {
        var bytes = Encoding.UTF8.GetBytes(sequence.ToString(CultureInfo.InvariantCulture));
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(string cursor, out long sequence)
    {
        sequence = 0;
        try
        {
            var base64 = cursor.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out sequence);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
