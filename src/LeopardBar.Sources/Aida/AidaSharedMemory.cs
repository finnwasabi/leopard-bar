using System.IO.MemoryMappedFiles;
using System.Text;

namespace LeopardBar.Sources.Aida;

/// <summary>
/// Reads AIDA64's sensor text from the <c>AIDA64_SensorValues</c> shared memory block.
/// AIDA64 publishes it only with "Enable shared memory" on (ini key <c>HWMonEnableSharedMem=1</c>).
/// </summary>
public static class AidaSharedMemory
{
    public const string MapName = "AIDA64_SensorValues";

    /// <summary>Returns the sensor text, or null when AIDA64 is not running or shared memory is off.</summary>
    public static string? TryRead()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
            using MemoryMappedViewStream view = map.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);
            var bytes = new byte[view.Length];
            int read = view.Read(bytes, 0, bytes.Length);
            int end = Array.IndexOf(bytes, (byte)0, 0, read);
            return Encoding.ASCII.GetString(bytes, 0, end < 0 ? read : end);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }
}
