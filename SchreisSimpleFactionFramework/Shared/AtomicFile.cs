using System;
using System.IO;

namespace FactionFramework;

internal static class AtomicFile
{
    internal static bool Write(string path, byte[] bytes, bool overwrite)
    {
        string target = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(target)!,
            $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            try
            {
                File.Move(temporary, target, overwrite);
                return true;
            }
            catch (IOException) when (!overwrite && File.Exists(target))
            {
                return false;
            }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
