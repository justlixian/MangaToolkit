namespace MangaToolkit;

/// <summary>
/// Port of Python's difflib.SequenceMatcher(None, a, b).ratio(), so fuzzy scores match the original app.
/// Strings are compared by code point, like Python does.
/// </summary>
public static class SequenceMatcher
{
    public static double Ratio(string a, string b)
    {
        var x = CodePoints(a);
        var y = CodePoints(b);
        var length = x.Length + y.Length;
        if (length == 0) return 1.0;
        return 2.0 * Matches(x, y) / length;
    }

    private static int[] CodePoints(string s) => s.EnumerateRunes().Select(r => r.Value).ToArray();

    private static int Matches(int[] a, int[] b)
    {
        // __chain_b: index of every position of each element of b, dropping "popular" ones in long inputs.
        var b2j = new Dictionary<int, List<int>>();
        for (var i = 0; i < b.Length; i++)
        {
            if (!b2j.TryGetValue(b[i], out var list)) b2j[b[i]] = list = new List<int>();
            list.Add(i);
        }
        if (b.Length >= 200)
        {
            var ntest = b.Length / 100 + 1;
            foreach (var key in b2j.Where(kv => kv.Value.Count > ntest).Select(kv => kv.Key).ToList())
                b2j.Remove(key);
        }

        var total = 0;
        var queue = new Stack<(int Alo, int Ahi, int Blo, int Bhi)>();
        queue.Push((0, a.Length, 0, b.Length));
        while (queue.Count > 0)
        {
            var (alo, ahi, blo, bhi) = queue.Pop();
            var (i, j, k) = LongestMatch(a, b, b2j, alo, ahi, blo, bhi);
            if (k == 0) continue;
            total += k;
            if (alo < i && blo < j) queue.Push((alo, i, blo, j));
            if (i + k < ahi && j + k < bhi) queue.Push((i + k, ahi, j + k, bhi));
        }
        return total;
    }

    private static (int I, int J, int K) LongestMatch(
        int[] a, int[] b, Dictionary<int, List<int>> b2j, int alo, int ahi, int blo, int bhi)
    {
        int besti = alo, bestj = blo, bestsize = 0;
        var j2len = new Dictionary<int, int>();
        for (var i = alo; i < ahi; i++)
        {
            var newj2len = new Dictionary<int, int>();
            if (b2j.TryGetValue(a[i], out var js))
            {
                foreach (var j in js)
                {
                    if (j < blo) continue;
                    if (j >= bhi) break;
                    var k = j2len.GetValueOrDefault(j - 1) + 1;
                    newj2len[j] = k;
                    if (k > bestsize) { besti = i - k + 1; bestj = j - k + 1; bestsize = k; }
                }
            }
            j2len = newj2len;
        }

        // Grow the match over equal elements that were dropped as "popular".
        while (besti > alo && bestj > blo && a[besti - 1] == b[bestj - 1]) { besti--; bestj--; bestsize++; }
        while (besti + bestsize < ahi && bestj + bestsize < bhi && a[besti + bestsize] == b[bestj + bestsize]) bestsize++;
        return (besti, bestj, bestsize);
    }
}
