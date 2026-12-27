using System.IO.Pipes;
using System.Text;
using LeopardBar.Core.State;
using LeopardBar.Sources.Audio;
using LeopardBar.Sources.RustySteel;

namespace LeopardBar.Sources.Tests;

public class RustySteelOutputTests
{
    private const string Good = """{"type":"status","status":{"sound":{"output":"main","outputs":[[1,"game"],[4,"media"]]}}}""" + "\n";
    private const string SoundOff = """{"type":"status","status":{"sound":null}}""" + "\n";

    private static readonly TimeSpan NoWait = TimeSpan.Zero;
    private static readonly AudioOutput Sonar = new("Sonar device", "sonar");

    private static string NewName() => "lb-test-" + Guid.NewGuid().ToString("N");

    private static NamedPipeServerStream Listen(string name) =>
        new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

    /// <summary>Accepts one client and answers each request with the next text; then closes, like a program that dies.</summary>
    private static async Task ServeAsync(NamedPipeServerStream pipe, params string[] answers)
    {
        await using (pipe)
        {
            await pipe.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(10));
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
            foreach (string answer in answers)
            {
                Assert.Equal("""{"type":"status"}""", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)));
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(answer));
                pipe.WaitForPipeDrain();
            }
        }
    }

    private static AudioOutputReader Reader(string pipe, string mode, AudioOutput? sonar = null, bool endpointKnown = true) => new(
        new RustySteelClient(pipe, NoWait, TimeSpan.FromMilliseconds(500)),
        _ => Task.FromResult(sonar),
        id => endpointKnown ? new CoreAudio.Endpoint(id, "Device " + id, null) : null,
        () => new CoreAudio.Endpoint("w", "Windows device", null))
    {
        Mode = mode,
    };

    [Theory]
    [InlineData("auto")]
    [InlineData("rustysteel")]
    public async Task RustySteelAnswers_ItsMediaDeviceIsShown(string mode)
    {
        string name = NewName();
        Task server = ServeAsync(Listen(name), Good, Good);
        using AudioOutputReader reader = Reader(name, mode, Sonar);
        Assert.Equal(new AudioOutput("Device media", "rustysteel"), await reader.ReadAsync());
        // Same connection: the server accepts only one.
        Assert.Equal("rustysteel", (await reader.ReadAsync())?.Source);
        Assert.Equal("RustySteel", reader.Detail);
        await server;
    }

    [Fact]
    public async Task RustySteelAbsent_FallsBackInOrder()
    {
        using AudioOutputReader auto = Reader(NewName(), "auto", Sonar);
        Assert.Equal("sonar", (await auto.ReadAsync())?.Source);

        using AudioOutputReader autoNoSonar = Reader(NewName(), "auto");
        Assert.Equal("Windows device", (await autoNoSonar.ReadAsync())?.Name);

        using AudioOutputReader chosen = Reader(NewName(), "rustysteel", Sonar);
        Assert.Equal("windows", (await chosen.ReadAsync())?.Source);
        Assert.Equal("Windows default (RustySteel is not running)", chosen.Detail);
    }

    [Fact]
    public async Task WindowsMode_AsksNobodyElse()
    {
        using AudioOutputReader reader = Reader(NewName(), "windows", Sonar);
        Assert.Equal("windows", (await reader.ReadAsync())?.Source);
        Assert.Equal("Windows default (chosen in Settings)", reader.Detail);
    }

    [Fact]
    public async Task SoundOffOrUnknownDevice_FallsBackToWindows()
    {
        string name = NewName();
        Task server = ServeAsync(Listen(name), SoundOff);
        using (AudioOutputReader reader = Reader(name, "rustysteel"))
        {
            Assert.Equal("windows", (await reader.ReadAsync())?.Source);
        }

        await server;
        name = NewName();
        server = ServeAsync(Listen(name), Good);
        using (AudioOutputReader reader = Reader(name, "rustysteel", endpointKnown: false))
        {
            Assert.Equal("windows", (await reader.ReadAsync())?.Source);
        }

        await server;
    }

    [Fact]
    public async Task ServerDiesMidAnswer_FallsBackThenReconnects()
    {
        string name = NewName();
        Task server = ServeAsync(Listen(name), Good, Good[..40]);
        using AudioOutputReader reader = Reader(name, "auto");
        Assert.Equal("rustysteel", (await reader.ReadAsync())?.Source);
        Assert.Equal("windows", (await reader.ReadAsync())?.Source);
        await server;
        Assert.Equal("windows", (await reader.ReadAsync())?.Source);

        server = ServeAsync(Listen(name), Good);
        Assert.Equal("rustysteel", (await reader.ReadAsync())?.Source);
        await server;
    }

    [Fact]
    public async Task ServerRestartsBetweenPolls_NoFallbackIsShown()
    {
        string name = NewName();
        await using NamedPipeServerStream next = Listen(name);
        Task first = ServeAsync(Listen(name), Good);
        using AudioOutputReader reader = Reader(name, "auto");
        // Windows connects a client to the oldest free instance or to the other one; run both so either order works.
        Task second = ServeAsync(next, Good);
        Assert.Equal("rustysteel", (await reader.ReadAsync())?.Source);
        await Task.WhenAny(first, second);
        Assert.Equal("rustysteel", (await reader.ReadAsync())?.Source);
        await Task.WhenAll(first, second);
    }

    [Fact]
    public async Task SilentServer_TimesOutToWindows()
    {
        string name = NewName();
        await using NamedPipeServerStream server = Listen(name);
        using AudioOutputReader reader = Reader(name, "rustysteel");
        Assert.Equal("windows", (await reader.ReadAsync().WaitAsync(TimeSpan.FromSeconds(5)))?.Source);
        Assert.Equal("Windows default (RustySteel does not answer)", reader.Detail);
    }

    [Fact]
    public async Task AfterAFailure_WaitsBeforeTryingAgain()
    {
        string name = NewName();
        using var client = new RustySteelClient(name, TimeSpan.FromMilliseconds(700));
        Assert.Null(await client.ReadOutputAsync());
        Task server = ServeAsync(Listen(name), Good);
        Assert.Null(await client.ReadOutputAsync());
        await Task.Delay(800);
        Assert.Equal("media", await client.ReadOutputAsync());
        await server;
    }
}
