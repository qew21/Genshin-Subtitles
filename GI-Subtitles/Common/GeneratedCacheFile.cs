using System;
using System.IO;
using System.Text;

namespace GI_Subtitles.Common
{
    internal static class GeneratedCacheFile
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal static void WriteJson(string path, string json)
        {
            Write(path, Utf8.GetByteCount(json), stream =>
            {
                using (var writer = new StreamWriter(stream, Utf8, 16384, leaveOpen: true))
                    writer.Write(json);
            });
        }

        // Growing a large file a few KB at a time can scatter it across thousands
        // of extents on HDDs. Reserve its size before writing. The final length
        // alone cannot distinguish a completed write from a partial one.
        internal static void Write(string path, long size, Action<Stream> write)
        {
            string temp = path + ".tmp." + Guid.NewGuid().ToString("N");
            bool created = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    65536, FileOptions.SequentialScan))
                {
                    created = true;
                    stream.SetLength(size);
                    write(stream);
                    if (stream.Position != size || stream.Length != size)
                        throw new InvalidDataException($"Expected {size} bytes for {path}, wrote {stream.Position}.");
                    stream.Flush(true);
                }

                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                created = false;
            }
            finally
            {
                if (created) File.Delete(temp);
            }
        }
    }
}
