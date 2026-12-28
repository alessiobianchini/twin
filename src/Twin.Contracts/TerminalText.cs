using System.Text;

namespace Twin.Contracts;

/// <summary>Text from outside (an email body, a model reply) made safe to print in a terminal.</summary>
public static class TerminalText
{
    /// <summary>Drops control characters (escape sequences, bell, carriage return) except newline and tab; CRLF becomes LF.</summary>
    public static string Sanitize(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\n' or '\t' || !char.IsControl(c))
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }
}
