using System.Text;
using EqLog.Application.Sessions;

namespace EqLog.Infrastructure.GameFiles;

/// <summary>A bounded, read-only snapshot using the same Latin-1 encoding and complete-line policy as LogTailer.</summary>
public sealed class LogHistorySource : ILogHistorySource
{
    public async Task ReadAsync(string path, Action<IReadOnlyList<string>> lines, Action<TailProgress> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        long length = stream.Length;
        long position = 0;
        long count = 0;
        var buffer = new byte[65536];
        var pending = new StringBuilder();
        var batch = new List<string>(2000);
        while (position < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - position)),
                cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new IOException("The log was truncated while reading history. Refresh to try again.");
            }
            position += read;
            int start = 0;
            for (int index = 0; index < read; index++)
            {
                if (buffer[index] != (byte)'\n')
                {
                    continue;
                }
                pending.Append(Encoding.Latin1.GetString(buffer, start, index - start));
                batch.Add(pending.ToString().TrimEnd('\r'));
                pending.Clear();
                start = index + 1;
                count++;
                if (batch.Count == 2000)
                {
                    lines(batch);
                    batch.Clear();
                }
            }
            pending.Append(Encoding.Latin1.GetString(buffer, start, read - start));
            progress(new(position, length, count, false));
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (batch.Count > 0)
        {
            lines(batch);
        }
        progress(new(position, length, count, true));
    }
}
