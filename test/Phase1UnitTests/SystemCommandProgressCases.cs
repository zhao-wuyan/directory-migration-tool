using System.IO;
using MigrationCore.Models.Cleanup;
using MigrationCore.Services.Cleanup;

internal static class SystemCommandProgressCases
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> test)
    {
        await test("DISM-percent-output-and-invalid-values", () =>
        {
            Require(CleanupOfficialApiHandlers.ParseDismPercent("[==== 42.5% ====]") == 42.5, "decimal progress missing");
            Require(CleanupOfficialApiHandlers.ParseDismPercent("[42,5%]") == 42.5, "localized progress missing");
            Require(CleanupOfficialApiHandlers.ParseDismPercent("[100.0%]") == 100, "completion progress missing");
            Require(CleanupOfficialApiHandlers.ParseDismPercent("101%") is null, "invalid percentage accepted");
            Require(CleanupOfficialApiHandlers.ParseDismPercent("version 10.0") is null, "version mistaken for progress");
            return Task.CompletedTask;
        });
        await test("DISM-carriage-return-streams-before-process-exit", async () =>
        {
            using var reader = new PausedReader("[20.0%]\r[40.0%]\r\n", "done");
            var lines = new List<string>();
            Task<string> read = SystemToolRunner.ReadCommandOutputAsync(reader, lines.Add, CancellationToken.None);
            Require(!read.IsCompleted && lines.SequenceEqual(new[] { "[20.0%]", "[40.0%]" }), "progress buffered until EOF");
            reader.Finish.SetResult();
            string output = await read;
            Require(output == "[20.0%]\r[40.0%]\r\ndone" && lines.Last() == "done", "output or final fragment lost");
        });
        await test("DISM-live-output-elapsed-and-exit-result", async () =>
        {
            CleanupRuleDefinition rule = BuiltInCleanupRules.FindById("win-winsxs-standard")!;
            var scan = new CleanupRuleScanResult(rule, [], [], 0, 1, 0, 0, [], true, "ready", DateTimeOffset.UtcNow);
            var messages = new List<string>();
            var details = new List<CleanupExecutionProgress>();
            string exe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var result = await CleanupOfficialApiHandlers.RunDismWithProgressAsync(exe,
                ["-NoProfile", "-NonInteractive", "-Command", "[Console]::Out.Write('[37.5%]' + [char]13); [Console]::Out.Flush(); Start-Sleep -Milliseconds 2200; [Console]::Error.WriteLine('probe-error'); exit 7"],
                scan, new Capture<string>(messages.Add), new Capture<CleanupExecutionProgress>(details.Add), 1, 2, CancellationToken.None);
            Require(result.ExitCode == 7 && result.Output.Contains("probe-error"), "process result lost");
            Require(messages.Any(s => s.Contains("37.5%") && s.Contains("00:00:01")), "no live output with elapsed time");
            Require(details.First().IsIndeterminate && details.Any(p => !p.IsIndeterminate && Math.Abs(p.OverallPercent - 68.75) < .001), "percentage not mapped across rules");
        });
    }

    private sealed class Capture<T>(Action<T> receive) : IProgress<T>
    {
        public void Report(T value) => receive(value);
    }

    private sealed class PausedReader(string first, string last) : TextReader
    {
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _step;
        public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            int step = _step++;
            if (step > 1) return 0;
            if (step == 1) await Finish.Task.WaitAsync(cancellationToken);
            string text = step == 0 ? first : last;
            text.AsMemory().CopyTo(buffer);
            return text.Length;
        }
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
