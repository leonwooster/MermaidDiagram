using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MermaidDiagramApp.Services.Logging
{
    /// <summary>
    /// Builds the app.log text for an unhandled / startup exception: where it was caught, then for the
    /// exception and every inner exception its type, HRESULT, message and stack trace. WinUI wraps
    /// XAML failures (E_XAMLPARSEFAILED 0x802B000A) around the real cause, so the whole chain matters.
    /// </summary>
    public static class CrashReportFormatter
    {
        /// <summary>Inner exceptions deeper than this are summarised, not listed (guards cycles).</summary>
        public const int MaxDepth = 8;

        /// <summary>
        /// Formats a crash report. <paramref name="reportedMessage"/> is the message the host reported
        /// alongside the exception (WinUI's UnhandledExceptionEventArgs.Message), listed when it adds
        /// something the exception's own message does not.
        /// </summary>
        public static string Format(string source, Exception? exception, string? reportedMessage = null, bool isTerminating = false)
        {
            var builder = new StringBuilder();
            builder.Append("Unhandled exception (").Append(string.IsNullOrWhiteSpace(source) ? "unknown source" : source).Append(')');
            if (isTerminating) builder.Append(" - the app is terminating");

            if (!string.IsNullOrWhiteSpace(reportedMessage)
                && (exception == null || !string.Equals(reportedMessage, exception.Message, StringComparison.Ordinal)))
            {
                builder.AppendLine().Append("Reported message: ").Append(reportedMessage);
            }

            if (exception == null)
            {
                builder.AppendLine().Append("(no exception object)");
                return builder.ToString();
            }

            var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
            AppendException(builder, exception, 0, seen);
            return builder.ToString();
        }

        /// <summary>"0x802B000A" — HRESULTs are read as unsigned hex, the way Windows reports them.</summary>
        public static string FormatHResult(int hresult) =>
            "0x" + unchecked((uint)hresult).ToString("X8", CultureInfo.InvariantCulture);

        private static void AppendException(StringBuilder builder, Exception exception, int depth, HashSet<Exception> seen)
        {
            var indent = new string(' ', depth * 2);
            if (depth > MaxDepth)
            {
                builder.AppendLine().Append(indent).Append("… further inner exceptions omitted");
                return;
            }
            if (!seen.Add(exception))
            {
                builder.AppendLine().Append(indent).Append("… (cycle: exception already listed)");
                return;
            }

            builder.AppendLine()
                   .Append(indent).Append(depth == 0 ? "Exception: " : "Inner exception: ")
                   .Append(exception.GetType().FullName)
                   .Append(" (HResult ").Append(FormatHResult(exception.HResult)).Append(')');
            builder.AppendLine().Append(indent).Append("Message: ").Append(exception.Message);

            var stack = exception.StackTrace;
            if (string.IsNullOrWhiteSpace(stack))
            {
                builder.AppendLine().Append(indent).Append("Stack trace: (none)");
            }
            else
            {
                builder.AppendLine().Append(indent).Append("Stack trace:");
                foreach (var line in stack.Split('\n'))
                {
                    var trimmed = line.TrimEnd('\r');
                    if (trimmed.Length > 0) builder.AppendLine().Append(indent).Append(trimmed);
                }
            }

            if (exception is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    AppendException(builder, inner, depth + 1, seen);
                }
            }
            else if (exception.InnerException != null)
            {
                AppendException(builder, exception.InnerException, depth + 1, seen);
            }
        }
    }
}
