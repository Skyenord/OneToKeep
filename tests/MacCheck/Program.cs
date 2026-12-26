using System.Diagnostics;
using System.Runtime.InteropServices;
using Xunit.Runners;

namespace OneToKeep.Tests;

/// <summary>Runs all tests, says in plain words how it went, and writes the details to a file. Every test works on made-up files in a temporary folder.</summary>
internal static class CheckProgram
{
    private static int Main(string[] args)
    {
        string report = Path.GetFullPath(args.FirstOrDefault() ?? "OneToKeep check result.txt");
        using var file = new StreamWriter(report) { AutoFlush = true };
        file.WriteLine($"OneToKeep check, {RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}, {DateTime.Now:yyyy-MM-dd HH:mm}");
        var gate = new object();
        int done = 0, failed = 0;
        var clock = Stopwatch.StartNew();
        using var end = new ManualResetEventSlim();
        using var runner = AssemblyRunner.WithoutAppDomain(typeof(CheckProgram).Assembly.Location);
        runner.OnTestPassed = _ => { lock (gate) if (++done % 20 == 0) Console.Write($"\r  {done} checks done"); };
        runner.OnTestFailed = t =>
        {
            lock (gate)
            {
                done++; failed++;
                Console.WriteLine($"\r  Not as expected: {t.TestDisplayName}");
                file.WriteLine($"\nFAILED {t.TestDisplayName}\n{t.ExceptionType}: {t.ExceptionMessage}\n{t.ExceptionStackTrace}\n{t.Output}");
            }
        };
        runner.OnErrorMessage = e => { lock (gate) { failed++; file.WriteLine($"\nERROR {e.MesssageType} {e.ExceptionType}: {e.ExceptionMessage}\n{e.ExceptionStackTrace}"); } };
        runner.OnExecutionComplete = _ => end.Set();
        runner.Start(new AssemblyRunnerStartOptions { DiagnosticMessages = false });
        end.Wait();
        while (runner.Status != AssemblyRunnerStatus.Idle) Thread.Sleep(50); // it can't be closed before that
        string result = failed == 0 && done > 0 ? $"All {done} checks passed" : $"{failed} of {done} checks did not go as expected";
        file.WriteLine($"\n{result}. {clock.Elapsed.TotalSeconds:0} seconds.");
        Console.WriteLine($"\r  {result}.          ");
        return failed == 0 && done > 0 ? 0 : 1;
    }
}
