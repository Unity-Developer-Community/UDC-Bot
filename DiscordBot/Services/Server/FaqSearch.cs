using System.Text;

namespace DiscordBot.Services.Server;

/// <summary>Looks up the server's FAQs, for both the text and slash versions of the command.</summary>
public static class FaqSearch
{
    public const string InvalidNumber = "Invalid FAQ ID selected.";
    public const string NothingFound = "No FAQs Found.";

    /// <summary>The number in <paramref name="s"/>, or -1.</summary>
    public static int ParseNumber(string s) => int.TryParse(s, out var id) ? id : -1;

    /// <summary>The FAQ whose keywords are closest to the query, or null when none has any.</summary>
    public static FaqData? Closest(IEnumerable<FaqData> faqs, string query)
    {
        var minimumScore = double.MaxValue;
        FaqData? mostSimilarFaq = null;

        foreach (var faq in faqs)
        {
            foreach (var keyword in faq.Keywords)
            {
                var curScore = CalculateScore(keyword, query);
                if (curScore < minimumScore)
                {
                    minimumScore = curScore;
                    mostSimilarFaq = faq;
                }
            }
        }

        return mostSimilarFaq;
    }

    public static Embed Card(FaqData faq) => new EmbedBuilder()
        .WithTitle($"{faq.Question}")
        .WithDescription($"{faq.Answer}")
        .WithColor(new Color(0x33CC00))
        .Build();

    /// <summary>All FAQs with their numbers and keywords.</summary>
    public static string List(IReadOnlyList<FaqData> faqs)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < faqs.Count; i++)
        {
            sb.Append($"{i + 1}. **{faqs[i].Question}** - {faqs[i].Answer}\n");
            if (faqs[i].Keywords.Length > 0)
                sb.Append($"[{string.Join(", ", faqs[i].Keywords)}]\n\n");
        }
        return sb.ToString();
    }

    private static double CalculateScore(string s1, string s2)
    {
        double curScore = 0;
        var i = 0;

        foreach (var q in s1.Split(' '))
        {
            foreach (var x in s2.Split(' '))
            {
                i++;
                if (x.Equals(q))
                    curScore -= 50;
                else
                    curScore += x.CalculateLevenshteinDistance(q);
            }
        }

        curScore /= i;
        return curScore;
    }
}
