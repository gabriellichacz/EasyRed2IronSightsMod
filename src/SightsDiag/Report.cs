using System;
using System.IO;
using System.Text;
using BepInEx.Logging;

namespace SightsDiag;

/// <summary>Text report flushed line by line, so a native crash still leaves everything up to the failing step.</summary>
public sealed class Report : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly ManualLogSource _log;

    public Report(string path, ManualLogSource log)
    {
        _writer = new StreamWriter(path, false, new UTF8Encoding(false)) { AutoFlush = true };
        _log = log;
    }

    public void Line(string text = "") => _writer.WriteLine(text);

    public void Line(FormattableString text) => _writer.WriteLine(FormattableString.Invariant(text));

    /// <summary>Runs one independent step; a failure is recorded and does not stop the remaining steps.</summary>
    public void Section(string title, Action body)
    {
        Line();
        Line("=== " + title + " ===");
        _log.LogInfo("Step: " + title);
        try
        {
            body();
        }
        catch (Exception e)
        {
            Line("!! FAILED: " + e);
            _log.LogWarning(title + " failed: " + e.Message);
        }
    }

    public void Dispose() => _writer.Dispose();
}
