using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using BepInEx;
using BepInEx.Logging;

namespace SightsDiag;

/// <summary>
/// A native crash cannot be caught, so the running step is noted on disk. If the note is still there at the next
/// start, that step crashed the game: it is skipped from then on and the unfinished report is zipped.
/// </summary>
internal static class CrashGuard
{
    private static readonly HashSet<string> Skipped = new();

    private static string Root => Path.Combine(Paths.BepInExRootPath, "SightsDiag");
    private static string RunningFile => Path.Combine(Root, "running.txt");
    private static string SkipFile => Path.Combine(Root, "skip.txt");

    public static void Recover(ManualLogSource log)
    {
        try
        {
            Directory.CreateDirectory(Root);
            if (File.Exists(RunningFile))
            {
                var step = File.ReadAllText(RunningFile).Trim();
                File.AppendAllText(SkipFile, step + Environment.NewLine);
                File.Delete(RunningFile);
                log.LogWarning("The game closed during step '" + step + "'. It will be skipped. Delete " + SkipFile + " to try it again.");
            }
            if (File.Exists(SkipFile))
                foreach (var line in File.ReadAllLines(SkipFile))
                    if (line.Trim().Length > 0) Skipped.Add(line.Trim());
            foreach (var folder in Directory.GetDirectories(Root))
                if (!File.Exists(folder + ".zip")) Pack(folder);
        }
        catch (Exception e)
        {
            log.LogWarning("Could not recover the previous run: " + e.Message);
        }
    }

    public static bool IsSkipped(string step) => Skipped.Contains(step);

    public static void Enter(string step) => File.WriteAllText(RunningFile, step);

    public static void Leave() => File.Delete(RunningFile);

    public static void Pack(string folder) => ZipFile.CreateFromDirectory(folder, folder + ".zip");
}
