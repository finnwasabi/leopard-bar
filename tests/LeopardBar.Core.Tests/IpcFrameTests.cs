using System.Buffers;
using System.Text;
using System.Text.Json;
using LeopardBar.Core.Ipc;
using Xunit;

namespace LeopardBar.Core.Tests;

public class IpcFrameTests
{
    [Fact]
    public void Frame_IsBase64OnTheWire_AndRoundTrips()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9];
        var message = new IpcMessage { Id = 7, FrameNumber = 42, Frame = new ReadOnlyMemory<byte>([9, .. jpeg, 9], 1, jpeg.Length) };

        string line = IpcProtocol.Serialize(message);

        Assert.Contains("\"frame\":\"" + Convert.ToBase64String(jpeg) + "\"", line, StringComparison.Ordinal);
        IpcMessage back = IpcProtocol.ParseMessage(line)!;
        Assert.Equal(jpeg, back.Frame!.Value.ToArray());
        Assert.Equal(42, back.FrameNumber);
    }

    [Fact]
    public void NoFrame_IsLeftOut()
    {
        string line = IpcProtocol.Serialize(new IpcMessage { Id = 1, FrameNumber = 3 });

        Assert.DoesNotContain("frame\"", line, StringComparison.Ordinal);
        Assert.Null(IpcProtocol.ParseMessage(line)!.Frame);
    }

    [Fact]
    public void Utf8Writer_MatchesStringSerializer()
    {
        var message = new IpcMessage { Id = 2, Error = "Ừ thì \"quoted\"", Frame = new byte[] { 1, 2, 3 }, AfterSend = () => { } };
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            IpcProtocol.Serialize(writer, message);
        }

        Assert.Equal(IpcProtocol.Serialize(message), Encoding.UTF8.GetString(buffer.WrittenSpan));
        Assert.DoesNotContain("afterSend", IpcProtocol.Serialize(message), StringComparison.OrdinalIgnoreCase);
    }
}
