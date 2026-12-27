using System.Diagnostics;
using System.Globalization;
using System.Text;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using LeopardBar.Render.Themes;
using LeopardBar.Sources.Themes;
using LeopardBar.Sources.Video;
using SkiaSharp;

namespace LeopardBar.Probe;

/// <summary>
/// <c>lbprobe themes</c>: cloud store, import of vendor packages into the library, rendering to PNG, and the
/// accuracy check (SSIM of our render against the preview inside each package).
/// </summary>
internal static class ThemeProbe
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static async Task<int> Run(string[] args)
    {
        string verb = args.Length > 1 ? args[1] : "help";
        string lib = PanelProbe.Str(args, "--lib", string.Empty);
        ThemeLibrary library = lib.Length == 0 ? ThemeLibrary.Default : new ThemeLibrary(lib);
        switch (verb)
        {
            case "cloud":
                return await Cloud(args).ConfigureAwait(false);
            case "download":
                return await Download(args).ConfigureAwait(false);
            case "import":
                return Import(args, library);
            case "list":
                foreach (ThemeEntry e in library.List())
                {
                    Console.WriteLine($"{e.Id}  {e.Theme.Width}x{e.Theme.Height}  layers={e.Theme.Layers.Count}  '{e.Theme.Name}'");
                }

                return 0;
            case "render":
                return Render(args, library);
            case "states":
                return States(args, library);
            case "previews":
                return Previews(args);
            case "reel":
                return Reel(args);
            case "eval":
                return Eval(args);
            case "video":
                return VideoBench(args, library);
            case "video-compare":
                return VideoCompare(args, library);
            case "compare-frame":
                return await CompareFrame(args, library).ConfigureAwait(false);
            case "editor-roundtrip":
                return await EditorRoundTrip(args, library).ConfigureAwait(false);
            default:
                Console.WriteLine("lbprobe themes cloud [--refresh] | download <themeId...|--all> [--to dir] | import <file.ht|dir> [--lib dir]");
                Console.WriteLine("               list | render <id> --png out.png | previews [folder] [--png dir] | reel <dir> [--frames N] [--fps N] | eval <dir of .ht> --out dir [--count N] | video <id> [--seconds N]");
                Console.WriteLine("               compare-frame [--out dir]   (agent frame before compression vs the editor preview)");
                return 0;
        }
    }

    /// <summary>
    /// Asks the running agent to save its next frame before compression with the data and time it drew it with, draws
    /// the same theme through the editor's preview path with that data and time, and compares the pixels.
    /// </summary>
    private static async Task<int> CompareFrame(string[] args, ThemeLibrary library)
    {
        string dir = Path.GetFullPath(PanelProbe.Str(args, "--out", Path.Combine(Path.GetTempPath(), "lb-frame")));
        Directory.CreateDirectory(dir);
        using (var pipe = new System.IO.Pipes.NamedPipeClientStream(".", LeopardBar.Core.Ipc.IpcProtocol.PipeName, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly))
        {
            await pipe.ConnectAsync(3000).ConfigureAwait(false);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            string request = LeopardBar.Core.Ipc.IpcProtocol.Serialize(new LeopardBar.Core.Ipc.IpcRequest { Id = 1, Command = LeopardBar.Core.Ipc.IpcCommands.DumpFrame, Path = dir });
            await writer.WriteLineAsync(request).ConfigureAwait(false);
            string? line;
            LeopardBar.Core.Ipc.IpcMessage? reply = null;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                reply = LeopardBar.Core.Ipc.IpcProtocol.ParseMessage(line);
                if (reply?.Id == 1)
                {
                    break;
                }
            }

            if (reply is not { Ok: true })
            {
                Console.WriteLine("agent: " + (reply?.Error ?? "no answer"));
                return 1;
            }
        }

        LeopardBar.Core.Ipc.FrameDump dump = LeopardBar.Core.Ipc.FrameDump.Parse(File.ReadAllText(Path.Combine(dir, "frame.json")))
            ?? throw new InvalidDataException("frame.json is empty.");
        ThemeEntry entry = library.TryLoad(dump.ThemeId) ?? throw new InvalidOperationException($"The agent shows '{dump.ThemeId}', which is not a library theme.");
        using SKBitmap agent = SKBitmap.Decode(Path.Combine(dir, "frame.png"), new SKImageInfo(1, 1, SKColorType.Bgra8888, SKAlphaType.Opaque).WithSize(
            dump.Angle is 90 or 270 ? dump.Height : dump.Width, dump.Angle is 90 or 270 ? dump.Width : dump.Height));
        AppState state = dump.State.ToState();
        Console.WriteLine($"theme {entry.Id}, drawn at {dump.Now:O}, panel {dump.Width}x{dump.Height} angle {dump.Angle}, video {(entry.Theme.Background.Media is { } m && HtImporter.IsVideo(m) ? "yes (frames differ by time)" : "no")}");
        foreach (bool interactive in new[] { false, true })
        {
            using var preview = new EditorPreview(dump.Width, dump.Height, dump.Angle);
            preview.Load(entry.Theme, entry.AssetDirectory, null);
            preview.Draw(state, dump.Now, interactive);
            (long differ, int maxDiff) = Diff(agent, preview.Bitmap);
            long total = (long)agent.Width * agent.Height;
            string name = interactive ? "editor-dragging.png" : "editor.png";
            using (SKData png = preview.Bitmap.Encode(SKEncodedImageFormat.Png, 100))
            using (FileStream file = File.Create(Path.Combine(dir, name)))
            {
                png.SaveTo(file);
            }

            Console.WriteLine(string.Create(Inv, $"{(interactive ? "editor while dragging (no caches)" : "editor at rest (cached, as the agent)")}: {differ} of {total} pixels differ, largest channel difference {maxDiff}{(differ == 0 ? ", identical bytes" : string.Empty)} -> {name}"));
        }

        return 0;
    }

    /// <summary>
    /// Checks the editor without the window: opens a library theme in a <see cref="LeopardBar.Core.Editor.ThemeDocument"/>,
    /// edit it the way the editor does (still background instead of video, move and recolor layers, add a data value),
    /// save it as a copy like "Save as a copy", show it on the panel through IPC, then compare the agent's frame with
    /// the editor preview. The panel goes back to the theme it showed before.
    /// </summary>
    private static async Task<int> EditorRoundTrip(string[] args, ThemeLibrary library)
    {
        string id = args.Length > 2 ? args[2] : throw new ArgumentException("Give a theme id.");
        ThemeEntry source = library.TryLoad(id) ?? throw new InvalidOperationException($"No theme {id}.");
        var doc = new LeopardBar.Core.Editor.ThemeDocument(LeopardBar.Core.Editor.LayerTree.Copy(source.Theme));
        doc.Edit("Background", t =>
        {
            t.Background.Media = null;
            t.Background.Color = "#14202AFF";
        });
        var leaves = LeopardBar.Core.Editor.LayerTree.Walk(doc.Theme).Where(x => x.Layer.Type != LayerType.Group).Select(x => x.Layer.Id).ToList();
        doc.BeginGesture("Move");
        doc.UpdateGesture(t => LeopardBar.Core.Editor.LayerTree.Move(LeopardBar.Core.Editor.LayerTree.Find(t, leaves[0])!.Value.Layer, 40, 10));
        doc.EndGesture();
        doc.Edit("Color", t =>
        {
            foreach (var x in LeopardBar.Core.Editor.LayerTree.Walk(t).Where(x => x.Layer.Type is LayerType.Text or LayerType.Value))
            {
                x.Layer.Color = "#F2B84BFF";
            }
        });
        doc.Edit("Add", t => LeopardBar.Core.Editor.LayerTree.Insert(t, new ThemeLayer
        {
            Id = LeopardBar.Core.Editor.LayerTree.NewId(t, LayerType.Value),
            Type = LayerType.Value,
            Key = "time.now",
            Format = "HH:mm",
            X = 60,
            Y = 360,
            Font = new ThemeFont { Family = "Bahnschrift", Size = 64, Bold = true },
            Color = "#FFFFFFFF",
        }));
        doc.Theme.Name = "Edit test";
        string copyId = library.UniqueId(id + "-edit-test");
        byte[] picture = EditorPreview.RenderPicture(doc.Theme, source.AssetDirectory, new AppState(), DateTimeOffset.Now);
        ThemeEntry copy = library.Duplicate(source, doc.Theme, copyId, picture);
        Console.WriteLine($"saved {copy.Id}: {doc.Theme.Layers.Count} top layers, undo steps {(doc.CanUndo ? "yes" : "no")}");

        using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", LeopardBar.Core.Ipc.IpcProtocol.PipeName, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(3000).ConfigureAwait(false);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        int next = 1;
        async Task<LeopardBar.Core.Ipc.IpcMessage> Ask(LeopardBar.Core.Ipc.IpcRequest r)
        {
            r.Id = next++;
            await writer.WriteLineAsync(LeopardBar.Core.Ipc.IpcProtocol.Serialize(r)).ConfigureAwait(false);
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (LeopardBar.Core.Ipc.IpcProtocol.ParseMessage(line) is { } m && m.Id == r.Id)
                {
                    return m;
                }
            }

            throw new IOException("The agent closed the pipe.");
        }

        LeopardBar.Core.Ipc.IpcMessage status = await Ask(new LeopardBar.Core.Ipc.IpcRequest { Command = LeopardBar.Core.Ipc.IpcCommands.Status }).ConfigureAwait(false);
        LeopardBar.Core.Settings.AgentSettings before = status.Status!.Settings;
        LeopardBar.Core.Settings.AgentSettings show = before.Clone();
        show.Page = "theme";
        show.Theme = copy.Id;
        await Ask(new LeopardBar.Core.Ipc.IpcRequest { Command = LeopardBar.Core.Ipc.IpcCommands.SetSettings, Settings = show }).ConfigureAwait(false);
        await Task.Delay(1500).ConfigureAwait(false);
        int result = await CompareFrame(args, library).ConfigureAwait(false);
        if (!args.Contains("--keep"))
        {
            using var pipe2 = new System.IO.Pipes.NamedPipeClientStream(".", LeopardBar.Core.Ipc.IpcProtocol.PipeName, System.IO.Pipes.PipeDirection.InOut,
                System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
            await pipe2.ConnectAsync(3000).ConfigureAwait(false);
            using var w2 = new StreamWriter(pipe2, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var r2 = new StreamReader(pipe2, Encoding.UTF8, leaveOpen: true);
            await w2.WriteLineAsync(LeopardBar.Core.Ipc.IpcProtocol.Serialize(new LeopardBar.Core.Ipc.IpcRequest { Id = 1, Command = LeopardBar.Core.Ipc.IpcCommands.SetSettings, Settings = before })).ConfigureAwait(false);
            await r2.ReadLineAsync().ConfigureAwait(false);
            Console.WriteLine($"panel back on {before.Page} {before.Theme}");
        }

        return result;
    }

    private static (long Differ, int Max) Diff(SKBitmap a, SKBitmap b)
    {
        if (a.Width != b.Width || a.Height != b.Height)
        {
            throw new InvalidOperationException($"Sizes differ: {a.Width}x{a.Height} and {b.Width}x{b.Height}.");
        }

        long differ = 0;
        int max = 0;
        for (int y = 0; y < a.Height; y++)
        {
            ReadOnlySpan<byte> ra = a.GetPixelSpan().Slice(y * a.RowBytes, a.Width * 4);
            ReadOnlySpan<byte> rb = b.GetPixelSpan().Slice(y * b.RowBytes, b.Width * 4);
            for (int x = 0; x < ra.Length; x += 4)
            {
                int d = Math.Max(Math.Max(Math.Abs(ra[x] - rb[x]), Math.Abs(ra[x + 1] - rb[x + 1])), Math.Abs(ra[x + 2] - rb[x + 2]));
                if (d > 0)
                {
                    differ++;
                    max = Math.Max(max, d);
                }
            }
        }

        return (differ, max);
    }

    private static async Task<int> Cloud(string[] args)
    {
        using var store = new CloudThemeStore();
        IReadOnlyList<CloudTheme> themes = await store.ListAsync(args.Contains("--refresh")).ConfigureAwait(false);
        foreach (IGrouping<string, CloudTheme> g in themes.GroupBy(t => $"{t.Width}x{t.Height}").OrderByDescending(g => g.Count()))
        {
            Console.WriteLine($"{g.Key}: {g.Count()}");
        }

        Console.WriteLine($"total {themes.Count} for this panel, list cached at {CloudThemeStore.CacheFile}");
        return 0;
    }

    private static async Task<int> Download(string[] args)
    {
        using var store = new CloudThemeStore();
        IReadOnlyList<CloudTheme> themes = await store.ListAsync(false).ConfigureAwait(false);
        string to = PanelProbe.Str(args, "--to", CloudThemeStore.DownloadDirectory);
        IEnumerable<CloudTheme> pick = args.Contains("--all")
            ? themes
            : themes.Where(t => args.Skip(2).Contains(t.ThemeId, StringComparer.Ordinal));
        foreach (CloudTheme t in pick)
        {
            string path = await store.DownloadAsync(t, to).ConfigureAwait(false);
            Console.WriteLine($"{t.ThemeId} -> {path} ({new FileInfo(path).Length} bytes)");
        }

        return 0;
    }

    private static int Import(string[] args, ThemeLibrary library)
    {
        string source = args.Length > 2 ? args[2] : throw new ArgumentException("Give a .ht file or a folder.");
        IEnumerable<string> files = Directory.Exists(source) ? Directory.EnumerateFiles(source, "*.ht") : [source];
        foreach (string file in files)
        {
            try
            {
                ThemeEntry entry = library.ImportHt(File.ReadAllBytes(file), PanelProbe.Str(args, "--name", string.Empty));
                using var renderer = new ThemeRenderer(entry.Theme, entry.AssetDirectory);
                IEnumerable<string> notes = entry.Theme.Origin!.Warnings.Concat(renderer.Warnings);
                Console.WriteLine($"{entry.Id}: {entry.Theme.Width}x{entry.Theme.Height}, {entry.Theme.Layers.Count} layers -> {entry.Directory}");
                foreach (string w in notes)
                {
                    Console.WriteLine("  note: " + w);
                }
            }
            catch (InvalidDataException ex)
            {
                Console.WriteLine($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }

        return 0;
    }

    private static int Render(string[] args, ThemeLibrary library)
    {
        string id = args.Length > 2 ? args[2] : throw new ArgumentException("Give a theme id.");
        ThemeEntry entry = library.TryLoad(id) ?? throw new ArgumentException($"No theme {id} in {library.Root}.");
        string png = PanelProbe.Str(args, "--png", id + ".png");
        using SKBitmap bitmap = RenderTheme(entry, SampleState(), SampleTime, videoSeconds: 1);
        Save(bitmap, png);
        Console.WriteLine($"wrote {png}");
        return 0;
    }

    /// <summary>
    /// Renders a theme in every state the dashboard must survive (no music, long, CJK and emoji
    /// titles, no artwork, Sonar off, AIDA64 off, DSX off, low battery, charging) into one PNG per state.
    /// </summary>
    private static int States(string[] args, ThemeLibrary library)
    {
        string id = args.Length > 2 ? args[2] : throw new ArgumentException("Give a theme id.");
        ThemeEntry entry = library.TryLoad(id) ?? throw new ArgumentException($"No theme {id} in {library.Root}.");
        string outDir = PanelProbe.Str(args, "--out", id + "-states");
        Directory.CreateDirectory(outDir);
        foreach ((string name, AppState state) in FixtureStates())
        {
            using SKBitmap bitmap = RenderTheme(entry, state, SampleTime, videoSeconds: 0.5);
            string png = Path.Combine(outDir, name + ".png");
            Save(bitmap, png);
            Console.WriteLine($"wrote {png}");
        }

        return 0;
    }

    /// <summary>Draws <c>preview.jpg</c> for every theme in a folder of built-in themes, with music playing and moving graphs.</summary>
    private static int Previews(string[] args)
    {
        string root = args.Length > 2 && !args[2].StartsWith('-') ? args[2] : Path.Combine("assets", "themes");
        string? pngs = args.Contains("--png") ? PanelProbe.Str(args, "--png", ".") : null;
        AppState state = FixtureStates().First(f => f.Name == "playing").State;
        state = state with
        {
            System = state.System! with { GpuMemoryUsedMb = 6349 },
            Media = state.Media! with { Title = "Night drive home", Artist = "The Spotted Cats" },
        };
        foreach (ThemeEntry entry in new ThemeLibrary(root).List())
        {
            using var renderer = new ThemeRenderer(entry.Theme, entry.AssetDirectory);
            using var bitmap = new SKBitmap(entry.Theme.Width, entry.Theme.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var canvas = new SKCanvas(bitmap);
            for (int i = 59; i >= 0; i--)
            {
                double Wave(double middle, double swing, double speed) => middle + (swing * Math.Sin(i * speed) * Math.Cos(i * speed * 0.37));
                SystemSnapshot sys = i == 0 ? state.System! : state.System! with
                {
                    CpuPercent = Wave(26, 20, 0.55), GpuPercent = Wave(48, 38, 0.21), RamPercent = Wave(46, 3, 0.1),
                };
                renderer.Draw(canvas, state with { System = sys }, SampleTime.AddSeconds(-i));
            }

            using SKData jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 88);
            File.WriteAllBytes(entry.PreviewPath, jpeg.ToArray());
            if (pngs is not null)
            {
                Save(bitmap, Path.Combine(pngs, entry.Id + ".png"));
            }

            Console.WriteLine($"{entry.Id}: {jpeg.Size} bytes; {string.Join("; ", renderer.Warnings)}");
        }

        return 0;
    }

    /// <summary>Numbered pictures of every built-in theme with values that move, for the animation in the README.</summary>
    private static int Reel(string[] args)
    {
        string output = args.Length > 2 && !args[2].StartsWith('-') ? args[2] : throw new ArgumentException("Give a folder.");
        int frames = PanelProbe.Int(args, "--frames", 30), fps = PanelProbe.Int(args, "--fps", 12);
        AppState state = FixtureStates().First(f => f.Name == "playing").State;
        SystemSnapshot sys = state.System!;
        foreach (ThemeEntry entry in new ThemeLibrary(Path.Combine("assets", "themes")).List())
        {
            using var renderer = new ThemeRenderer(entry.Theme, entry.AssetDirectory);
            using var bitmap = new SKBitmap(entry.Theme.Width, entry.Theme.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var canvas = new SKCanvas(bitmap);
            for (int i = -60 * fps; i < frames; i += i < 0 ? fps : 1)
            {
                double t = (double)i / fps;
                double Wave(double middle, double swing, double speed) => Math.Clamp(middle + (swing * Math.Sin(t * speed)), 0, 100);
                double cpu = Wave(34, 24, 1.9), gpu = Wave(56, 34, 1.3);
                renderer.Draw(canvas, state with
                {
                    System = sys with
                    {
                        CpuPercent = cpu, CpuClockMhz = Math.Round((3600 + (cpu * 9)) / 25) * 25, GpuPercent = gpu, GpuTempC = Math.Round(50 + (gpu / 9)),
                        GpuClockMhz = Math.Round(gpu * 26), GpuMemoryUsedMb = 6349, RamPercent = Wave(47, 1.5, 0.8), DiskPercent = Wave(12, 9, 2.3),
                        NetDownKBps = 1200 + (700 * Math.Sin(t)),
                    },
                    Media = state.Media! with { Title = "Night drive home", Artist = "The Spotted Cats" },
                }, SampleTime.AddSeconds(t));
                if (i >= 0)
                {
                    Save(bitmap, Path.Combine(output, $"{entry.Id}-{i:D3}.png"));
                }
            }
        }

        return 0;
    }

    /// <summary>Made-up but realistic data. No real names: devices are "Pad 1", "Pad 2".</summary>
    internal static IEnumerable<(string Name, AppState State)> FixtureStates()
    {
        byte[] cover = SampleCover();
        AppState baseState = SampleState() with
        {
            Output = new AudioOutput("Headphones (USB Audio)", "sonar", 48000, 24, 2),
            Devices = new ValueList<DeviceBattery>(
            [
                new DeviceBattery { Key = "mouse:1", Name = "Wireless mouse", Kind = PeripheralKind.Mouse, Percent = 76, Via = "2.4 GHz receiver", UpdatedAt = SampleTime },
                new DeviceBattery { Key = "dsx:pad1", Name = "Pad 1", Kind = PeripheralKind.Gamepad, Percent = 60, Via = "Bluetooth", UpdatedAt = SampleTime },
                new DeviceBattery { Key = "dsx:pad2", Name = "Pad 2", Kind = PeripheralKind.Gamepad, Percent = 40, Via = "Bluetooth", UpdatedAt = SampleTime },
            ]),
        };
        NowPlaying Song(string title, string artist, bool artwork = true) => new()
        {
            AppId = "Chrome",
            Title = title,
            Artist = artist,
            IsPlaying = true,
            Position = TimeSpan.FromSeconds(84),
            Duration = TimeSpan.FromSeconds(238),
            PositionAt = SampleTime,
            ArtworkVersion = artwork ? 1 : 0,
            Artwork = artwork ? cover : ReadOnlyMemory<byte>.Empty,
        };

        AppState playing = baseState with { Media = Song("Ừ thì đường về nhà phượng vĩ", "Hà Anh Tuấn") };
        yield return ("playing", playing);
        yield return ("no-music", baseState);
        yield return ("long-title", baseState with { Media = Song("Một bài hát có cái tên rất là dài để xem chữ có tràn ra ngoài khung hay không (Live at Hòa Bình Theater)", "Nghệ sĩ có tên cũng dài, Ban nhạc khách mời") });
        yield return ("cjk-title", baseState with { Media = Song("夜に駆ける", "YOASOBI") });
        yield return ("emoji-title", baseState with { Media = Song("Night 🧟 late mix", "Pad 1") });
        yield return ("no-artwork", baseState with { Media = Song("Ừ thì đường về nhà phượng vĩ", "Hà Anh Tuấn", artwork: false) });
        yield return ("paused", playing with { Media = playing.Media! with { IsPlaying = false } });
        yield return ("sonar-off", playing with { Output = new AudioOutput("Speakers (Realtek High Definition Audio)", "windows", 48000, 16, 2) });
        yield return ("aida-off", playing with
        {
            System = new SystemSnapshot { Source = "pdh", CpuPercent = 23, GpuPercent = 41, RamPercent = 47, RamUsedMb = 15 * 1024, RamTotalMb = 32 * 1024 },
        });
        yield return ("dsx-off", playing with { Devices = new ValueList<DeviceBattery>(playing.Devices.Where(d => d.Kind != PeripheralKind.Gamepad)) });
        yield return ("low-battery", playing with
        {
            Devices = new ValueList<DeviceBattery>(playing.Devices.Select(d => d.Kind == PeripheralKind.Mouse ? d with { Percent = 12 }
                : d.Key == "dsx:pad2" ? d with { Percent = 10 } : d)),
        });
        yield return ("charging", playing with
        {
            Devices = new ValueList<DeviceBattery>(playing.Devices.Select(d => d.Kind == PeripheralKind.Mouse ? d with { Percent = 34, Charging = true }
                : d.Key == "dsx:pad1" ? d with { Percent = 10, Charging = true } : d)),
        });
        yield return ("full-load", baseState with
        {
            System = new SystemSnapshot { Source = "windows", CpuPercent = 100, GpuPercent = 100, RamPercent = 100, DiskPercent = 100, GpuTempC = 104, CpuClockMhz = 5712, GpuClockMhz = 3120, GpuMemoryUsedMb = 24000, NetDownKBps = 118784, NetUpKBps = 118784, CpuName = "Intel Core i9-14900KS Processor" },
        });
        yield return ("one-pad", playing with { Devices = new ValueList<DeviceBattery>(playing.Devices.Where(d => d.Key != "dsx:pad2")) });
        yield return ("mouse-asleep", playing with
        {
            Devices = new ValueList<DeviceBattery>(playing.Devices.Select(d => d.Kind == PeripheralKind.Mouse ? d with { Asleep = true } : d)),
        });
        yield return ("no-output", playing with { Output = null });
    }

    /// <summary>A generated 300 by 300 artwork (no real album art in the repo).</summary>
    private static byte[] SampleCover()
    {
        using var bitmap = new SKBitmap(300, 300, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap))
        {
            using var shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(300, 300),
                [new SKColor(0xFF, 0x6F, 0xAE), new SKColor(0x3C, 0x7B, 0xFF)], SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = shader, IsAntialias = true };
            canvas.DrawRect(0, 0, 300, 300, paint);
            using var ring = new SKPaint { Color = SKColors.White.WithAlpha(200), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 14 };
            canvas.DrawCircle(150, 150, 90, ring);
        }

        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Imports every package in a folder, renders it and scores it against its preview.</summary>
    private static int Eval(string[] args)
    {
        string dir = args.Length > 2 ? args[2] : throw new ArgumentException("Give a folder of .ht files.");
        string outDir = PanelProbe.Str(args, "--out", "theme-eval");
        int count = PanelProbe.Int(args, "--count", int.MaxValue);
        bool video = args.Contains("--video");
        Directory.CreateDirectory(outDir);
        var library = new ThemeLibrary(Path.Combine(outDir, "lib"));
        var csv = new StringBuilder("themeId,size,layers,video,ssim,warnings\n");
        var scores = new List<double>();
        int done = 0;
        foreach (string file in Directory.EnumerateFiles(dir, "*.ht").Order(StringComparer.Ordinal))
        {
            if (done >= count)
            {
                break;
            }

            ThemeEntry entry;
            try
            {
                entry = library.ImportHt(File.ReadAllBytes(file));
            }
            catch (InvalidDataException ex)
            {
                Console.WriteLine($"{Path.GetFileName(file)}: import failed: {ex.Message}");
                continue;
            }

            bool hasVideo = entry.Theme.Background.Media is { } bg && HtImporter.IsVideo(bg)
                || Flat(entry.Theme.Layers).Any(l => l.Type == LayerType.Video);
            if (hasVideo != video || !File.Exists(entry.PreviewPath))
            {
                continue;
            }

            using SKBitmap ours = RenderTheme(entry, SampleState(), SampleTime, videoSeconds: 0.5);
            using SKBitmap? preview = SKBitmap.Decode(entry.PreviewPath);
            if (preview is null || preview.Width != ours.Width || preview.Height != ours.Height)
            {
                Console.WriteLine($"{entry.Id}: preview size differs, skipped");
                continue;
            }

            double ssim = Ssim.Compute(ours, preview);
            scores.Add(ssim);
            Save(ours, Path.Combine(outDir, entry.Id + ".ours.png"));
            using SKBitmap pair = SideBySide(ours, preview);
            Save(pair, Path.Combine(outDir, entry.Id + ".pair.png"));
            using var r = new ThemeRenderer(entry.Theme, entry.AssetDirectory);
            int warnings = entry.Theme.Origin!.Warnings.Count + r.Warnings.Count;
            csv.Append(Inv, $"{entry.Id},{entry.Theme.Width}x{entry.Theme.Height},{Flat(entry.Theme.Layers).Count()},{hasVideo},{ssim:F4},{warnings}\n");
            Console.WriteLine(string.Create(Inv, $"{entry.Id}  ssim={ssim:F4}  layers={Flat(entry.Theme.Layers).Count()}  warnings={warnings}"));
            done++;
        }

        File.WriteAllText(Path.Combine(outDir, "ssim.csv"), csv.ToString());
        if (scores.Count > 0)
        {
            scores.Sort();
            Console.WriteLine(string.Create(Inv,
                $"themes={scores.Count} min={scores[0]:F4} median={(scores[(scores.Count - 1) / 2] + scores[scores.Count / 2]) / 2:F4} mean={scores.Average():F4} >=0.85: {scores.Count(s => s >= 0.85)}"));
        }

        return 0;
    }

    /// <summary>Plays a video theme through the full frame path (render + JPEG) at 30 fps and reports timing and CPU.</summary>
    private static int VideoBench(string[] args, ThemeLibrary library)
    {
        string id = args.Length > 2 ? args[2] : throw new ArgumentException("Give a theme id.");
        ThemeEntry entry = library.TryLoad(id) ?? throw new ArgumentException($"No theme {id}.");
        int seconds = PanelProbe.Int(args, "--seconds", 20);
        bool software = args.Contains("--software");
        var players = new List<VideoPlayer>();
        using var renderer = new ThemeRenderer(entry.Theme, entry.AssetDirectory, path =>
        {
            VideoPlayer? p = VideoPlayer.Open(path, preferHardware: !software);
            if (p is not null)
            {
                players.Add(p);
            }

            return p;
        });
        using var surface = new LeopardBar.Render.PanelSurface(1920, 462, 270);
        using var encoder = new LeopardBar.Render.TurboJpegEncoder();
        AppState state = SampleState();
        var self = Process.GetCurrentProcess();
        TimeSpan cpu0 = self.TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        var times = new List<double>();
        long bytes = 0;
        int frames = 0;
        TimeSpan next = TimeSpan.Zero;
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            TimeSpan now = clock.Elapsed;
            if (now < next)
            {
                Thread.Sleep(next - now);
                continue;
            }

            next += TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 30);
            long t0 = Stopwatch.GetTimestamp();
            SKCanvas c = surface.BeginFrame();
            ThemeRenderer.ApplyOrientation(c, entry.Theme, surface.Width, surface.Height);
            renderer.Draw(c, state, DateTimeOffset.Now);
            bytes += encoder.Encode(surface.Bitmap, 85).Length;
            times.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            frames++;
        }

        self.Refresh();
        double cpuPct = (self.TotalProcessorTime - cpu0).TotalMilliseconds / clock.Elapsed.TotalMilliseconds / Environment.ProcessorCount * 100;
        times.Sort();
        Console.WriteLine(string.Create(Inv,
            $"{id}: frames={frames} fps={frames / clock.Elapsed.TotalSeconds:F1} render+enc p50/p95/p99={times[times.Count / 2]:F2}/{times[(int)(times.Count * 0.95)]:F2}/{times[(int)(times.Count * 0.99)]:F2} ms " +
            $"jpegKB={bytes / 1024.0 / Math.Max(1, frames):F0} cpu={cpuPct:F2}% ws={self.WorkingSet64 / 1048576}MB private={self.PrivateMemorySize64 / 1048576}MB"));
        foreach (string w in renderer.Warnings)
        {
            Console.WriteLine("  note: " + w);
        }

        foreach (VideoPlayer p in players)
        {
            Console.WriteLine($"  video: {p.Mode} {p.Width}x{p.Height} decoded={p.Version}");
        }

        using SKBitmap shot = new(entry.Theme.Width, entry.Theme.Height);
        using (var c = new SKCanvas(shot))
        {
            renderer.Draw(c, state, DateTimeOffset.Now);
        }

        Save(shot, id + ".video.png");
        return 0;
    }

    /// <summary>A decoder that ignores size requests: frames arrive at the file's size and the renderer scales them.</summary>
    private sealed class NativeSizeVideo(VideoPlayer inner) : IVideoFrames
    {
        public int Width => inner.Width;

        public int Height => inner.Height;

        public int NativeWidth => inner.NativeWidth;

        public int NativeHeight => inner.NativeHeight;

        public long Version => inner.Version;

        public void RequestSize(int width, int height)
        {
        }

        public bool UseLatest(VideoFrameAction draw) => inner.UseLatest(draw);

        public void Dispose() => inner.Dispose();
    }

    /// <summary>
    /// Compares the video layers of a theme drawn from frames decoded at the file's size (scaled by Skia, the old
    /// path) against frames decoded at the drawn size (scaled by Media Foundation), same frame numbers, SSIM per frame.
    /// </summary>
    private static int VideoCompare(string[] args, ThemeLibrary library)
    {
        string id = args.Length > 2 ? args[2] : throw new ArgumentException("Give a theme id.");
        ThemeEntry entry = library.TryLoad(id) ?? throw new ArgumentException($"No theme {id}.");
        int count = PanelProbe.Int(args, "--frames", 10);
        int every = PanelProbe.Int(args, "--every", 15);
        string outDir = PanelProbe.Str(args, "--out", string.Empty);

        // Only the moving parts: the background and video layers, so text drawn identically on both sides does not lift the score.
        var theme = new LbTheme
        {
            Width = entry.Theme.Width,
            Height = entry.Theme.Height,
            Background = entry.Theme.Background,
            Layers = [.. entry.Theme.Layers.Where(l => l.Type == LayerType.Video)],
        };

        var players = new List<VideoPlayer>();
        VideoPlayer Open(string path, bool ownReadback = true)
        {
            VideoPlayer p = VideoPlayer.Open(path, preferHardware: true, stepped: true) ?? throw new FileNotFoundException(path);
            p.OwnReadback = ownReadback;
            players.Add(p);
            return p;
        }

        // --readback: both sides decode at the drawn size; the left reads frames through Media Foundation's copy, the right
        // through the agent's own staging texture. They should match byte for byte.
        bool readback = args.Contains("--readback");

        // --copy: the right side plays a scaled copy made by VideoPlayer.Transcode (what the agent uses for oversized files).
        var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        VideoPlayer.CopyQuality = (uint)PanelProbe.Int(args, "--quality", (int)VideoPlayer.CopyQuality);
        if (args.Contains("--copy"))
        {
            using var sizing = new ThemeRenderer(theme, entry.AssetDirectory, path =>
            {
                VideoPlayer p = Open(path);
                copies[path] = string.Empty;
                return p;
            });
            using var scratch = new SKBitmap(theme.Width, theme.Height);
            using var scratchCanvas = new SKCanvas(scratch);
            sizing.Draw(scratchCanvas, SampleState(), SampleTime);
            players.ForEach(p => p.WaitOpen(TimeSpan.FromSeconds(10)));
            sizing.Draw(scratchCanvas, SampleState(), SampleTime);
            int k = 0;
            foreach (string source in copies.Keys.ToList())
            {
                (int w, int h) = players[k++].RequestedOutput;
                string copy = Path.Combine(Path.GetTempPath(), $"lb-copy-{w}x{h}-{Path.GetFileName(source)}");
                var clock = Stopwatch.StartNew();
                if (!VideoPlayer.Transcode(source, copy, w, h, 30, () => false, out string? error))
                {
                    throw new InvalidOperationException("Copy failed: " + error);
                }

                Console.WriteLine(string.Create(Inv, $"copy {w}x{h} {new FileInfo(copy).Length} bytes in {clock.Elapsed.TotalSeconds:F1} s"));
                copies[source] = copy;
            }

            players.ForEach(p => p.Dispose());
            players.Clear();
        }

        using var oldRenderer = new ThemeRenderer(theme, entry.AssetDirectory, path => readback ? Open(path, ownReadback: false) : new NativeSizeVideo(Open(path)));
        using var newRenderer = new ThemeRenderer(theme, entry.AssetDirectory, path => Open(copies.GetValueOrDefault(path) is { Length: > 0 } c ? c : path));
        using var oldBmp = new SKBitmap(theme.Width, theme.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var newBmp = new SKBitmap(theme.Width, theme.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var oldCanvas = new SKCanvas(oldBmp);
        using var newCanvas = new SKCanvas(newBmp);
        AppState state = SampleState();

        void DrawBoth()
        {
            oldRenderer.Draw(oldCanvas, state, SampleTime);
            newRenderer.Draw(newCanvas, state, SampleTime);
        }

        // First draw opens the players; once open, the next draw sends the size request before any frame is decoded.
        DrawBoth();
        foreach (VideoPlayer p in players)
        {
            p.WaitOpen(TimeSpan.FromSeconds(10));
        }

        DrawBoth();
        var scores = new List<double>();
        for (int i = 0; i < count; i++)
        {
            for (int s = 0; s < (i == 0 ? 1 : every); s++)
            {
                long[] before = [.. players.Select(p => p.Version)];
                foreach (VideoPlayer p in players)
                {
                    p.Step();
                }

                var wait = Stopwatch.StartNew();
                while (players.Select((p, k) => p.Version > before[k]).Any(advanced => !advanced))
                {
                    if (wait.Elapsed.TotalSeconds > 10)
                    {
                        throw new TimeoutException("The decoder stopped producing frames: " + string.Join(", ", players.Select(p => p.Mode)));
                    }

                    Thread.Sleep(1);
                }
            }

            DrawBoth();
            double ssim = Ssim.Compute(oldBmp, newBmp);
            scores.Add(ssim);
            string same = string.Empty;
            if (readback)
            {
                ReadOnlySpan<byte> x = oldBmp.GetPixelSpan(), y = newBmp.GetPixelSpan();
                int diff = 0;
                for (int b = 0; b < x.Length; b++)
                {
                    diff += x[b] != y[b] ? 1 : 0;
                }

                same = string.Create(Inv, $" differing bytes={diff}");
            }

            Console.WriteLine(string.Create(Inv, $"frame {players[0].Version,5}: ssim={ssim:F4}{same}"));
            if (outDir.Length > 0 && i == 0)
            {
                Directory.CreateDirectory(outDir);
                Save(oldBmp, Path.Combine(outDir, id + ".native.png"));
                Save(newBmp, Path.Combine(outDir, id + ".scaled.png"));
            }
        }

        foreach (VideoPlayer p in players)
        {
            Console.WriteLine($"  video: {p.Mode} native {p.NativeWidth}x{p.NativeHeight}, decoded {p.Width}x{p.Height}");
        }

        Console.WriteLine(string.Create(Inv, $"{id}: min={scores.Min():F4} mean={scores.Average():F4} over {scores.Count} frames"));
        return 0;
    }

    internal static readonly DateTimeOffset SampleTime = new(2026, 11, 24, 12, 34, 56, TimeSpan.FromHours(7));

    /// <summary>Plausible readings so gauges are partly filled. Not the vendor's capture values.</summary>
    internal static AppState SampleState() => new()
    {
        System = new SystemSnapshot
        {
            Source = "sample",
            CpuPercent = 23,
            CpuTempC = 52,
            CpuClockMhz = 4100,
            CpuPowerW = 48,
            CpuName = "AMD Ryzen 7 5700X3D",
            GpuPercent = 41,
            GpuTempC = 58,
            GpuClockMhz = 2430,
            GpuPowerW = 120,
            GpuName = "AMD Radeon RX 7800 XT",
            RamPercent = 47,
            RamUsedMb = 15 * 1024,
            RamTotalMb = 32 * 1024,
            MemClockMhz = 3166,
            DiskPercent = 12,
            DiskReadMBps = 3.4,
            DiskWriteMBps = 1.2,
            DiskTempC = 38,
            DiskUsedGb = 334,
            DiskTotalGb = 477,
            NetDownKBps = 1200,
            NetUpKBps = 150,
        },
    };

    internal static SKBitmap RenderTheme(ThemeEntry entry, AppState state, DateTimeOffset now, double videoSeconds)
    {
        var videos = new List<IVideoFrames>();
        using var renderer = new ThemeRenderer(entry.Theme, entry.AssetDirectory, path =>
        {
            IVideoFrames? v = VideoPlayer.Open(path, preferHardware: true);
            if (v is not null)
            {
                videos.Add(v);
            }

            return v;
        });
        var bitmap = new SKBitmap(entry.Theme.Width, entry.Theme.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        renderer.Draw(canvas, state, now);
        if (videos.Count > 0)
        {
            // Let the decoder produce frames, then draw again.
            var wait = Stopwatch.StartNew();
            while (wait.Elapsed.TotalSeconds < videoSeconds + 3 && videos.Any(v => v.Version == 0))
            {
                Thread.Sleep(20);
            }

            Thread.Sleep(TimeSpan.FromSeconds(videoSeconds));
            renderer.Draw(canvas, state, now);
        }

        return bitmap;
    }

    private static IEnumerable<ThemeLayer> Flat(IEnumerable<ThemeLayer> layers) =>
        layers.SelectMany(l => l.Type == LayerType.Group && l.Children is { } c ? Flat(c) : [l]);

    private static SKBitmap SideBySide(SKBitmap ours, SKBitmap preview)
    {
        bool landscape = ours.Width >= ours.Height;
        var pair = new SKBitmap(landscape ? ours.Width : ours.Width * 2 + 8, landscape ? ours.Height * 2 + 8 : ours.Height);
        using var c = new SKCanvas(pair);
        c.Clear(SKColors.Magenta);
        var s = new SKSamplingOptions(SKFilterMode.Nearest);
        using SKImage a = SKImage.FromBitmap(ours);
        using SKImage b = SKImage.FromBitmap(preview);
        c.DrawImage(a, 0, 0, s, null);
        c.DrawImage(b, landscape ? 0 : ours.Width + 8, landscape ? ours.Height + 8 : 0, s, null);
        return pair;
    }

    internal static void Save(SKBitmap bitmap, string path)
    {
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }
}

/// <summary>Structural similarity on luma with a 7×7 uniform window (scikit-image defaults, sample covariance).</summary>
internal static class Ssim
{
    public static double Compute(SKBitmap a, SKBitmap b)
    {
        int w = a.Width, h = a.Height;
        double[] x = Luma(a), y = Luma(b);
        const int win = 7;
        const double n = win * win;
        const double c1 = (0.01 * 255) * (0.01 * 255), c2 = (0.03 * 255) * (0.03 * 255);
        double[] sx = Integral(x, w, h, v => v), sy = Integral(y, w, h, v => v);
        double[] sxx = Integral(x, w, h, v => v * v), syy = Integral(y, w, h, v => v * v);
        double[] sxy = IntegralProduct(x, y, w, h);
        double sum = 0;
        long count = 0;
        double cov = n / (n - 1);
        for (int r = 0; r + win <= h; r++)
        {
            for (int c = 0; c + win <= w; c++)
            {
                double mx = Box(sx, w, r, c, win) / n, my = Box(sy, w, r, c, win) / n;
                double vx = cov * ((Box(sxx, w, r, c, win) / n) - (mx * mx));
                double vy = cov * ((Box(syy, w, r, c, win) / n) - (my * my));
                double vxy = cov * ((Box(sxy, w, r, c, win) / n) - (mx * my));
                sum += ((2 * mx * my) + c1) * ((2 * vxy) + c2) / (((mx * mx) + (my * my) + c1) * (vx + vy + c2));
                count++;
            }
        }

        return sum / count;
    }

    private static double[] Luma(SKBitmap bmp)
    {
        var l = new double[bmp.Width * bmp.Height];
        for (int yy = 0; yy < bmp.Height; yy++)
        {
            for (int xx = 0; xx < bmp.Width; xx++)
            {
                SKColor p = bmp.GetPixel(xx, yy);
                l[(yy * bmp.Width) + xx] = (0.299 * p.Red) + (0.587 * p.Green) + (0.114 * p.Blue);
            }
        }

        return l;
    }

    private static double[] Integral(double[] v, int w, int h, Func<double, double> f)
    {
        var s = new double[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            double row = 0;
            for (int x = 0; x < w; x++)
            {
                row += f(v[(y * w) + x]);
                s[((y + 1) * (w + 1)) + x + 1] = s[(y * (w + 1)) + x + 1] + row;
            }
        }

        return s;
    }

    private static double[] IntegralProduct(double[] a, double[] b, int w, int h)
    {
        var s = new double[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            double row = 0;
            for (int x = 0; x < w; x++)
            {
                row += a[(y * w) + x] * b[(y * w) + x];
                s[((y + 1) * (w + 1)) + x + 1] = s[(y * (w + 1)) + x + 1] + row;
            }
        }

        return s;
    }

    private static double Box(double[] s, int w, int r, int c, int win)
    {
        int stride = w + 1;
        return s[((r + win) * stride) + c + win] - s[(r * stride) + c + win] - s[((r + win) * stride) + c] + s[(r * stride) + c];
    }
}
