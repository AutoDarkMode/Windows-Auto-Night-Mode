#region copyright
//  Copyright (C) 2022 Auto Dark Mode
//
//  This program is free software: you can redistribute it and/or modify
//  it under the terms of the GNU General Public License as published by
//  the Free Software Foundation, either version 3 of the License, or
//  (at your option) any later version.
//
//  This program is distributed in the hope that it will be useful,
//  but WITHOUT ANY WARRANTY; without even the implied warranty of
//  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
//  GNU General Public License for more details.
//
//  You should have received a copy of the GNU General Public License
//  along with this program.  If not, see <https://www.gnu.org/licenses/>.
#endregion
using System;
using System.Collections.Generic;
using System.IO;
using NLog;
using NLog.Common;
using NLog.Targets;

namespace AutoDarkModeSvc.Core;

/// <summary>
/// A <see cref="FileTarget"/> that keeps a single log file at a bounded size.
/// Once the file grows past <see cref="MaxFileSize"/>, the oldest lines are removed so that only the newest
/// <see cref="PrunedFileSize"/> bytes remain. The file path never changes, so readers can always open the same file.
/// </summary>
/// <remarks>
/// Requires <see cref="FileTarget.KeepFileOpen"/> to be false, because the file is rewritten between writes.
/// </remarks>
public class PruningFileTarget : FileTarget
{
    /// <summary>
    /// File size in bytes above which the file gets pruned.
    /// </summary>
    public long MaxFileSize { get; set; } = 20 * 1024 * 1024;

    /// <summary>
    /// Number of bytes (newest lines) to keep after pruning.
    /// </summary>
    public long PrunedFileSize { get; set; } = 10 * 1024 * 1024;

    /// <summary>
    /// Number of writes between two file size checks. The file can exceed <see cref="MaxFileSize"/> by at most this many lines.
    /// </summary>
    public int CheckInterval { get; set; } = 64;

    // starts at zero so the first write checks the file, which also trims an oversized log left over from a previous run
    private int writesUntilCheck;

    public PruningFileTarget(string name) : base(name)
    {
        KeepFileOpen = false;
    }

    // NLog serializes calls to Write on a target, so the file is not written to while it is being pruned
    protected override void Write(LogEventInfo logEvent)
    {
        CheckSize(logEvent, 1);
        base.Write(logEvent);
    }

    // batched writes happen when the target is wrapped, for example by an AsyncTargetWrapper
    protected override void Write(IList<AsyncLogEventInfo> logEvents)
    {
        if (logEvents.Count > 0) CheckSize(logEvents[0].LogEvent, logEvents.Count);
        base.Write(logEvents);
    }

    private void CheckSize(LogEventInfo logEvent, int writes)
    {
        if (writesUntilCheck <= 0)
        {
            writesUntilCheck = CheckInterval;
            PruneIfTooLarge(FileName.Render(logEvent));
        }
        writesUntilCheck -= writes;
    }

    private void PruneIfTooLarge(string path)
    {
        try
        {
            FileInfo info = new(path);
            if (!info.Exists || info.Length <= MaxFileSize) return;

            using FileStream fs = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            long keep = Math.Min(PrunedFileSize, fs.Length);
            fs.Seek(fs.Length - keep, SeekOrigin.Begin);
            byte[] tail = new byte[keep];
            fs.ReadExactly(tail);

            // start at the first complete line; '\n' never occurs inside a multi-byte UTF-8 sequence
            int start = Array.IndexOf(tail, (byte)'\n') + 1;
            byte[] marker = Encoding.GetBytes($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | Info | {nameof(PruningFileTarget)}: " +
                $"log file exceeded {MaxFileSize / 1024 / 1024} MiB, older entries were removed{Environment.NewLine}");

            fs.SetLength(0);
            fs.Write(marker);
            fs.Write(tail, start, tail.Length - start);
        }
        catch (Exception ex)
        {
            InternalLogger.Warn(ex, "PruningFileTarget: failed to prune {0}", path);
        }
    }
}
