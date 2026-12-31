using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace MermaidDiagramApp.Services.Logging
{
    /// <summary>
    /// Appends log entries to a size-rotated file. Callers only format and enqueue; a single
    /// background task drains the queue in batches and writes each batch with one file append,
    /// so logging never blocks the UI thread on disk I/O. Call <see cref="Flush"/> or
    /// <see cref="Dispose"/> on exit to persist queued entries.
    /// </summary>
    public sealed class RollingFileLogSink : ILogSink, ILogFileProvider, IDisposable
    {
        /// <summary>Most entries written by a single file append.</summary>
        internal const int MaxBatchEntries = 512;

        private static readonly TimeSpan DefaultShutdownTimeout = TimeSpan.FromSeconds(3);

        private readonly string _logDirectory;
        private readonly string _baseFileName;
        private readonly long _fileSizeLimitBytes;
        private readonly int _maxRetainedFiles;
        private readonly Channel<QueueItem> _queue;
        private readonly Task _writerTask;
        private int _disposed;

        public RollingFileLogSink(string logDirectory,
                                  string baseFileName,
                                  long fileSizeLimitBytes,
                                  int maxRetainedFiles)
        {
            if (string.IsNullOrWhiteSpace(logDirectory))
            {
                throw new ArgumentException("Log directory cannot be null or empty", nameof(logDirectory));
            }

            if (string.IsNullOrWhiteSpace(baseFileName))
            {
                throw new ArgumentException("Base file name cannot be null or empty", nameof(baseFileName));
            }

            if (fileSizeLimitBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(fileSizeLimitBytes));
            }

            if (maxRetainedFiles <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxRetainedFiles));
            }

            _logDirectory = logDirectory;
            _baseFileName = baseFileName;
            _fileSizeLimitBytes = fileSizeLimitBytes;
            _maxRetainedFiles = maxRetainedFiles;

            Directory.CreateDirectory(_logDirectory);
            CurrentLogFilePath = Path.Combine(_logDirectory, _baseFileName);

            _queue = Channel.CreateUnbounded<QueueItem>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });
            _writerTask = Task.Run(ProcessQueueAsync);
        }

        public string LogsDirectory => _logDirectory;

        public string CurrentLogFilePath { get; private set; }

        /// <summary>
        /// Formats and queues the entry; the returned task completes immediately. Entries logged
        /// after <see cref="Dispose"/> are dropped.
        /// </summary>
        public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken = default)
        {
            if (entry == null)
            {
                throw new ArgumentNullException(nameof(entry));
            }

            _queue.Writer.TryWrite(QueueItem.ForText(FormatEntry(entry)));
            return Task.CompletedTask;
        }

        /// <summary>
        /// Completes once every entry queued before this call has been written to disk.
        /// </summary>
        public Task FlushAsync()
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_queue.Writer.TryWrite(QueueItem.ForFlush(completion)))
            {
                // Already shut down: everything that was accepted has been (or is being) written.
                return _writerTask;
            }
            return completion.Task;
        }

        /// <summary>
        /// Blocks until queued entries are written or <paramref name="timeout"/> elapses.
        /// Returns false on timeout.
        /// </summary>
        public bool Flush(TimeSpan timeout)
        {
            try
            {
                return FlushAsync().Wait(timeout);
            }
            catch (AggregateException)
            {
                return false;
            }
        }

        /// <summary>
        /// Stops accepting entries, writes everything still queued (waiting up to a few seconds)
        /// and stops the background writer. Safe to call more than once.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _queue.Writer.TryComplete();
            try
            {
                _writerTask.Wait(DefaultShutdownTimeout);
            }
            catch (AggregateException)
            {
                // Writer failures are already reported to the debugger; nothing more to do on exit.
            }
        }

        private async Task ProcessQueueAsync()
        {
            var reader = _queue.Reader;
            var batch = new StringBuilder();
            var flushes = new List<TaskCompletionSource<bool>>();

            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                var count = 0;
                while (count < MaxBatchEntries && reader.TryRead(out var item))
                {
                    if (item.Flush != null)
                    {
                        // Entries queued before the flush marker are in this batch; complete the
                        // marker once the batch is on disk.
                        flushes.Add(item.Flush);
                        break;
                    }

                    batch.Append(item.Text);
                    count++;
                }

                if (batch.Length > 0)
                {
                    WriteBatch(batch.ToString());
                    batch.Clear();
                }

                foreach (var flush in flushes)
                {
                    flush.TrySetResult(true);
                }
                flushes.Clear();
            }
        }

        private void WriteBatch(string payload)
        {
            try
            {
                var payloadBytes = Encoding.UTF8.GetByteCount(payload);
                Directory.CreateDirectory(_logDirectory);
                RotateIfNeeded(payloadBytes);
                File.AppendAllText(CurrentLogFilePath, payload, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                // Never let a logging failure take down the writer loop.
                System.Diagnostics.Debug.WriteLine($"RollingFileLogSink write failed: {ex.Message}");
            }
        }

        private static string FormatEntry(LogEntry entry)
        {
            // Secrets never reach the log file: the message (with its state) and the exception text
            // both go through the pattern-based redactor (spec §3.1.6).
            var message = new StringBuilder(entry.Message);
            if (entry.State is { Count: > 0 })
            {
                message.Append(" | ");
                message.Append(string.Join(", ", entry.State.Select(kv => $"{kv.Key}={kv.Value}")));
            }

            var builder = new StringBuilder();
            builder.Append('[')
                   .Append(entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"))
                   .Append("] [")
                   .Append(entry.Level)
                   .Append("] [")
                   .Append(entry.Category)
                   .Append("] ")
                   .Append(LogSanitizer.RedactSecrets(message.ToString()));

            if (entry.Exception is not null)
            {
                builder.AppendLine();
                builder.Append(LogSanitizer.RedactSecrets(entry.Exception.ToString()));
            }

            builder.AppendLine();
            return builder.ToString();
        }

        private void RotateIfNeeded(int payloadBytes)
        {
            var fileInfo = new FileInfo(CurrentLogFilePath);
            if (!fileInfo.Exists)
            {
                return; // AppendAllText creates it
            }

            if (fileInfo.Length == 0 || fileInfo.Length + payloadBytes <= _fileSizeLimitBytes)
            {
                return;
            }

            var timestamp = DateTimeOffset.Now.ToString("yyyyMMdd_HHmmss_fff");
            var baseName = Path.GetFileNameWithoutExtension(_baseFileName);
            var extension = Path.GetExtension(_baseFileName);
            var archivePath = Path.Combine(_logDirectory, $"{baseName}-{timestamp}{extension}");
            for (var suffix = 1; File.Exists(archivePath); suffix++)
            {
                archivePath = Path.Combine(_logDirectory, $"{baseName}-{timestamp}-{suffix}{extension}");
            }

            fileInfo.MoveTo(archivePath, overwrite: false);
            CurrentLogFilePath = Path.Combine(_logDirectory, _baseFileName);

            TrimOldFiles();
        }

        private void TrimOldFiles()
        {
            var files = Directory
                .EnumerateFiles(_logDirectory, Path.GetFileNameWithoutExtension(_baseFileName) + "-*" + Path.GetExtension(_baseFileName))
                .Select(path => new FileInfo(path))
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .ThenByDescending(info => info.Name, StringComparer.Ordinal)
                .ToList();

            if (files.Count <= _maxRetainedFiles)
            {
                return;
            }

            foreach (var file in files.Skip(_maxRetainedFiles))
            {
                try
                {
                    file.Delete();
                }
                catch
                {
                    // Swallow clean-up errors to avoid impacting logging pipeline
                }
            }
        }

        private readonly struct QueueItem
        {
            private QueueItem(string? text, TaskCompletionSource<bool>? flush)
            {
                Text = text;
                Flush = flush;
            }

            public string? Text { get; }

            public TaskCompletionSource<bool>? Flush { get; }

            public static QueueItem ForText(string text) => new(text, null);

            public static QueueItem ForFlush(TaskCompletionSource<bool> flush) => new(null, flush);
        }
    }
}
