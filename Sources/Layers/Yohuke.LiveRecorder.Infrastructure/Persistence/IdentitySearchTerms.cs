using System.Text;

namespace Yohuke.LiveRecorder.Infrastructure.Persistence;

internal static class IdentitySearchTerms
{
    internal static string[] Create(params string[] normalizedValues)
    {
        var terms = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in normalizedValues.Where(value => value.Length > 0))
        {
            terms.Add("=" + value);
            var runes = value.EnumerateRunes().Select(rune => rune.ToString()).ToArray();
            for (var i = 0; i < runes.Length; i++)
            {
                var token = "";
                for (var n = i; n < Math.Min(i + 3, runes.Length); n++)
                {
                    token += runes[n];
                    terms.Add("*" + token);
                }
            }
        }
        return terms.ToArray();
    }

    internal static string SubstringKey(string normalizedTerm) =>
        "*" + string.Concat(normalizedTerm.EnumerateRunes().TakeLast(3));
}
