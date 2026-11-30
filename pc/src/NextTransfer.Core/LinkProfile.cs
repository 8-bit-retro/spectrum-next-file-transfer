using System.Diagnostics;
using System.Globalization;
using System.Text;
using NextTransfer.Protocol;

namespace NextTransfer.Core;

/// <summary>Accumulated timing of completed requests of one message type.</summary>
public sealed record RequestTiming(MessageType Type, long Count, long Attempts, long BytesOut, long BytesIn,
    TimeSpan RoundTrip, TimeSpan FirstByte, TimeSpan Reply);

/// <summary>
/// Per-message-type request timing, measured on the PC (phase 6). Round trip = request write starts → reply frame
/// decoded; first byte = request write starts → first bytes read after it; reply = first byte → frame decoded.
/// </summary>
public sealed class LinkProfile
{
    private readonly Lock _lock = new();
    private readonly Dictionary<MessageType, long[]> _rows = [];   // count, attempts, out, in, rtt, ttfb, reply (Stopwatch ticks)

    internal void Record(MessageType type, int attempts, int bytesOut, int bytesIn, long sentAt, long firstByteAt, long completeAt)
    {
        if (firstByteAt == 0 || firstByteAt > completeAt)
            firstByteAt = completeAt;
        lock (_lock)
        {
            if (!_rows.TryGetValue(type, out var row))
                _rows[type] = row = new long[7];
            row[0]++;
            row[1] += attempts;
            row[2] += bytesOut;
            row[3] += bytesIn;
            row[4] += completeAt - sentAt;
            row[5] += Math.Max(0, firstByteAt - sentAt);
            row[6] += completeAt - firstByteAt;
        }
    }

    public void Reset()
    {
        lock (_lock) _rows.Clear();
    }

    public IReadOnlyList<RequestTiming> Snapshot()
    {
        lock (_lock)
        {
            return [.. _rows.OrderBy(r => r.Key).Select(r => new RequestTiming(r.Key, r.Value[0], r.Value[1], r.Value[2], r.Value[3],
                Stopwatch.GetElapsedTime(0, r.Value[4]), Stopwatch.GetElapsedTime(0, r.Value[5]), Stopwatch.GetElapsedTime(0, r.Value[6])))];
        }
    }
}

/// <summary>Formats a job's PC-side request timing and the Next's STATS breakdown as log lines.</summary>
public static class PerfReport
{
    public static IReadOnlyList<string> Format(string title, long bytes, TimeSpan elapsed, int baud, int chunkSize,
        IReadOnlyList<RequestTiming> rows, NextStats? next)
    {
        var inv = CultureInfo.InvariantCulture;
        var lines = new List<string>
        {
            string.Create(inv, $"PERF {title}: {bytes} B in {elapsed.TotalSeconds:F1} s = {Rate(bytes, elapsed)}, {baud} baud, chunk {chunkSize}"),
        };
        foreach (var r in rows)
        {
            if (r.Count == 0)
                continue;
            lines.Add(string.Create(inv,
                $"  PC  {r.Type,-9} n={r.Count} tries={r.Attempts} out={r.BytesOut} in={r.BytesIn} " +
                $"rtt={Ms(r.RoundTrip / r.Count)} 1st={Ms(r.FirstByte / r.Count)} reply={Ms(r.Reply / r.Count)} total={r.RoundTrip.TotalSeconds:F1}s"));
        }
        var data = rows.Where(r => r.Type is MessageType.Read or MessageType.Write && r.Count > 0).ToList();
        if (data.Count > 0)
        {
            long n = data.Sum(r => r.Count), payload = data.Sum(r => r.Type == MessageType.Read ? r.BytesIn : r.BytesOut);
            var rtt = TimeSpan.FromTicks(data.Sum(r => r.RoundTrip.Ticks) / n);
            lines.Add(string.Create(inv, $"  DATA n={n} {payload / n} wire B per request, {Ms(rtt)} per request"));
        }
        if (next is null)
        {
            lines.Add("  Next STATS not supported by this NXFT build");
        }
        else if (next.Requests > 0)
        {
            var n = next.Requests;
            var sb = new StringBuilder();
            sb.Append(inv, $"  Next n={n} per request: rx={Ms(next.ToTime(next.Rx) / n)} work={Ms(next.ToTime(next.Work) / n)} ");
            sb.Append(inv, $"(sd={Ms(next.ToTime(next.Sd) / n)}) tx={Ms(next.ToTime(next.Tx) / n)} gap={Ms(next.ToTime(next.Gap) / n)} ");
            sb.Append(inv, $"ui={Ms(next.ToTime(next.Ui) / n)}; totals rx={S(next.ToTime(next.Rx))} work={S(next.ToTime(next.Work))} ");
            sb.Append(inv, $"sd={S(next.ToTime(next.Sd))} tx={S(next.ToTime(next.Tx))} gap={S(next.ToTime(next.Gap))} ui={S(next.ToTime(next.Ui))}; ");
            sb.Append(inv, $"crc={next.CrcErrors} retries={next.Retries} ({next.Fps} Hz x {next.LinesPerFrame} lines)");
            lines.Add(sb.ToString());
        }
        return lines;
    }

    private static string Rate(long bytes, TimeSpan t) =>
        string.Create(CultureInfo.InvariantCulture, $"{(t.TotalSeconds > 0 ? bytes / 1024.0 / t.TotalSeconds : 0):F2} KB/s");

    private static string Ms(TimeSpan t) => string.Create(CultureInfo.InvariantCulture, $"{t.TotalMilliseconds:F1}ms");

    private static string S(TimeSpan t) => string.Create(CultureInfo.InvariantCulture, $"{t.TotalSeconds:F1}s");
}
