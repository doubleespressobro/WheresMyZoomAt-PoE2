using System;
using System.Linq;

namespace WheresMyZoomAt;

public static class SigScan
{
    // Returns the number of matches (stops at 2) and the offset of the first one.
    // "?" or "??" is a wildcard; "00" is a literal zero byte.
    public static int Find(byte[] data, string pattern, out int offset)
    {
        var p = pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.StartsWith('?') ? -1 : Convert.ToInt32(s, 16))
            .ToArray();
        offset = -1;
        var count = 0;

        for (var i = 0; i <= data.Length - p.Length && count < 2; i++)
        {
            var j = 0;
            while (j < p.Length && (p[j] < 0 || data[i + j] == p[j])) j++;
            if (j < p.Length) continue;
            if (count++ == 0) offset = i;
        }

        return count;
    }
}
