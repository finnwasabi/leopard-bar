using System.Diagnostics;
using LeopardBar.Core.Ipc;
using LeopardBar.Core.Settings;
using LeopardBar.Sources.Platform;
using LeopardBar.Sources.Updates;

namespace LeopardBar.Agent;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Contains("--quit"))
        {
            return QuitRunningAgent();
        }

        using var single = new Mutex(initiallyOwned: true, @"Local\LeopardBar.Agent", out bool created);
        if (!created)
        {
            return 1;
        }

        // Stay out of the way of games: below-normal priority for the whole process.
        using (Process self = Process.GetCurrentProcess())
        {
            self.PriorityClass = ProcessPriorityClass.BelowNormal;
        }

        using var log = new AgentLog();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Write($"fatal: unhandled {e.ExceptionObject}");
        log.Write($"agent {typeof(Program).Assembly.GetName().Version} starting, pid {Environment.ProcessId}");
        AgentSettings config = AgentSettings.Load(log.Write);
        log.Write($"config: brightness {config.Brightness}, maxFps {config.MaxFps}, page {config.Page}, theme {config.Theme}, battery {config.Battery}, processes {config.Processes}, deviceNames {config.DeviceNames.Count}, hidden {config.HiddenDevices.Count}, night {(config.NightDimming ? $"{config.NightStart} to {config.NightEnd} at {config.NightBrightness}" : "off")}, testActivity {config.TestActivity}, maxFrameBytes {config.MaxFrameBytes}");

        using var runtime = new AgentRuntime(log, config);
        using var updates = new UpdateService(
            new UpdateOptions
            {
                Current = typeof(Program).Assembly.GetName().Version!,
                Directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeopardBar", "updates"),
                Supported = File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe")),
            },
            config.CheckForUpdates,
            log.Write);
        using var tray = new TrayIcon();
        using var power = new PowerEvents();
        using var ipc = new IpcServer(log.Write, request =>
        {
            if (request.Command == IpcCommands.Quit)
            {
                // Used by the installer: quit like the tray menu does, so the panel gets CLEAR.
                log.Write("quit requested over IPC");
                tray.Close();
                return new IpcMessage { Id = request.Id };
            }

            if (request.Command == IpcCommands.CheckUpdate)
            {
                _ = updates.CheckAsync();
                return new IpcMessage { Id = request.Id, Status = Snapshot() };
            }

            if (request.Command == IpcCommands.InstallUpdate)
            {
                string? error = updates.Install();
                return new IpcMessage { Id = request.Id, Ok = error is null, Error = error };
            }

            IpcMessage reply = runtime.Handle(request);
            if (reply.Status is not null)
            {
                reply.Status.Update = updates.Info;
            }

            return reply;
        });

        AgentStatus Snapshot()
        {
            AgentStatus status = runtime.Snapshot();
            status.Update = updates.Info;
            return status;
        }

        // Status events: coalesce bursts (sensors tick every second, several sources at once) into at most one push per
        // 500 ms, and only while the window app is subscribed.
        int dirty = 0;
        runtime.Changed += () => Interlocked.Exchange(ref dirty, 1);
        updates.Changed += () => Interlocked.Exchange(ref dirty, 1);
        using var pusher = new Timer(_ =>
        {
            if (Interlocked.Exchange(ref dirty, 0) == 1 && ipc.HasSubscribers)
            {
                ipc.Broadcast(new IpcMessage { Event = "status", Status = Snapshot() });
            }
        }, null, 500, 500);

        using var side = new SideColumn(log.Write);
        side.Apply(config.SideColumn);
        power.Resumed += side.PollNow;
        runtime.SettingsChanged += next =>
        {
            side.Apply(next.SideColumn);
            updates.Enabled = next.CheckForUpdates;
        };

        tray.IsPaused = () => runtime.Paused;
        tray.PauseClicked += runtime.TogglePause;
        tray.OpenClicked += () => OpenApp(log);
        tray.QuitClicked += tray.Close;
        tray.ReadyUpdate = () => updates.Info is { State: UpdateState.Ready, Version: { } version } ? version : null;
        tray.UpdateClicked += () => updates.Install();
        tray.SessionEnding += () =>
        {
            log.Write("session ending (sign out, restart or shut down)");
            pusher.Change(Timeout.Infinite, Timeout.Infinite);
            runtime.Stop();
        };
        runtime.StatusChanged += tray.SetStatus;
        power.Suspending += runtime.OnSuspend;
        power.Resumed += runtime.OnResume;
        power.DisplaysOffChanged += runtime.OnDisplays;
        runtime.OnDisplays(power.DisplaysOff);
        if (!power.ReportsDisplays)
        {
            log.Write("power: Windows does not report the state of the displays, so the panel stays on without them");
        }

        runtime.Start();
        ipc.Start();
        updates.Start();
        tray.Run();

        log.Write("quit requested");
        pusher.Change(Timeout.Infinite, Timeout.Infinite);
        runtime.Stop();
        return 0;
    }

    /// <summary>Starts the window app installed next to the agent. The app itself keeps a single instance.</summary>
    private static void OpenApp(AgentLog log)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "LeopardBar.exe");
        try
        {
            using Process? _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            log.Write($"tray: cannot start {path}: {ex.Message}");
        }
    }

    /// <summary>
    /// <c>--quit</c>, for the installer: closes the window app, asks the running agent to quit, so the panel is cleared,
    /// and waits until both have. An agent that gives no answer is ended after 8 seconds.
    /// </summary>
    /// <returns>0 when nothing runs any more, 2 when the window app stays open because it asks about unsaved changes.</returns>
    private static int QuitRunningAgent()
    {
        int session = Process.GetCurrentProcess().SessionId;
        foreach (Process app in Process.GetProcessesByName("LeopardBar").Where(p => p.SessionId == session))
        {
            app.CloseMainWindow();
            if (!app.WaitForExit(5000))
            {
                return 2;
            }
        }

        Process[] running = [.. Process.GetProcessesByName("LeopardBar.Agent").Where(p => p.Id != Environment.ProcessId && p.SessionId == session)];
        if (running.Length == 0)
        {
            return 0;
        }

        try
        {
            using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", IpcProtocol.PipeName, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
            pipe.Write(System.Text.Encoding.UTF8.GetBytes(IpcProtocol.Serialize(new IpcRequest { Id = 1, Command = IpcCommands.Quit }) + "\n"));
            pipe.Flush();
            _ = pipe.ReadByte(); // the answer; closing before it can drop the request
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            // No answer: ended below.
        }

        foreach (Process agent in running)
        {
            try
            {
                if (!agent.WaitForExit(8000))
                {
                    agent.Kill();
                    agent.WaitForExit(3000);
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return 1;
            }
        }

        return 0;
    }
}
