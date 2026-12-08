using CallPeek.Core;

// Console harness for validating the SIP half against the real PBX from any OS.
// The Windows tray app uses exactly the same CallPeek.Core watcher underneath.

string configPath = args.Length > 0
    ? args[0]
    : Path.Combine(AppContext.BaseDirectory, "callpeek.json");

Console.WriteLine($"CallPeek probe - config: {configPath}");

WatcherConfig cfg;
try
{
    cfg = WatcherConfig.Load(configPath);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Config error: {ex.Message}");
    return 1;
}

Console.WriteLine($"Registering as extension {cfg.Extension} at {cfg.Server}:{cfg.ServerPort}");
Console.WriteLine("Watching for calls. Ctrl+C to stop.\n");

void Log(string line) => Console.WriteLine($"  [{DateTime.Now:HH:mm:ss}] {line}");

await using var watcher = new SipWatcher(cfg, Log);

watcher.StateChanged += (_, e) =>
{
    var detail = e.Detail is null ? "" : $" - {e.Detail}";
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] STATE: {e.State}{detail}");
};

watcher.CallStarted += (_, e) =>
{
    Console.WriteLine();
    Console.WriteLine("  ┌────────────────────────────────────────────");
    Console.WriteLine($"  │ INCOMING CALL: {e.Call.Label}");
    Console.WriteLine($"  │ name=\"{e.Call.DisplayName}\" number=\"{e.Call.Number}\"");
    Console.WriteLine("  └────────────────────────────────────────────");
    Console.WriteLine();
};

watcher.CallEnded += (_, e) =>
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] call ended ({e.Reason})\n");

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    Console.WriteLine("\nStopping (de-registering)...");
    stop.Cancel();
};

try
{
    // Not stop.Token: StopAsync still needs the watcher running to de-register.
    await watcher.StartAsync();
    await Task.Delay(Timeout.Infinite, stop.Token);
}
catch (OperationCanceledException)
{
    // Normal Ctrl+C path.
}

await watcher.StopAsync();
Console.WriteLine("Stopped.");
return 0;
