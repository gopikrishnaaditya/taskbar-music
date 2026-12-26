using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TaskbarMusic
{
    // Cover files kept on disk, so a saved page has its pictures after a restart or without a connection.
    // Each file is named by a hash of the picture's address and starts with its length, so half a file is noticed.
    static class CoverCache
    {
        const long Limit = 50 * 1024 * 1024;
        static readonly TimeSpan Lasts = TimeSpan.FromDays(7); // then asked for again, in case it changed
        static readonly object gate = new object();
        static long size = -1; // of the folder; -1 before it has been counted
        static int era;        // rises when the folder is cleared
        static bool complained;
        static Task writing = Task.FromResult(0);

        static string Folder { get { return Path.Combine(AppData.Folder, "covers"); } }

        // Note it before downloading: Keep drops a cover asked for before the last Clear.
        public static int Era { get { return Volatile.Read(ref era); } }

        static string FileOf(string url)
        {
            using (var hash = SHA256.Create())
                return Path.Combine(Folder, BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(url))).Replace("-", ""));
        }

        // Whether there is a copy young enough to use without asking again.
        public static bool Fresh(string url)
        {
            // A missing file counts as written in 1601, so it is not fresh.
            try { return DateTime.UtcNow - File.GetLastWriteTimeUtc(FileOf(url)) < Lasts; }
            catch (IOException ex) { Complain(ex); }
            catch (UnauthorizedAccessException ex) { Complain(ex); }
            return false;
        }

        // Returns null if there is no whole copy, of any age.
        public static byte[] Read(string url)
        {
            try
            {
                string file = FileOf(url);
                var info = new FileInfo(file);
                if (!info.Exists || info.Length < 4) return null;
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    var reader = new BinaryReader(stream);
                    int length = reader.ReadInt32();
                    return length == stream.Length - 4 ? reader.ReadBytes(length) : null;
                }
            }
            catch (IOException ex) { Complain(ex); }
            catch (UnauthorizedAccessException ex) { Complain(ex); }
            return null;
        }

        // Saves it behind the caller's back: a little later and one file at a time, so writing does not slow a page that is
        // still arriving.
        public static void Keep(string url, byte[] bytes, int asked)
        {
            lock (gate) writing = Task.WhenAll(writing, Task.Delay(2000)).ContinueWith(t => Write(url, bytes, asked), TaskScheduler.Default);
        }

        static void Write(string url, byte[] bytes, int asked)
        {
            string file = FileOf(url), half = file + "." + Guid.NewGuid().ToString("N");
            try
            {
                if (asked != Era) return; // cleared while it waited: it does not touch the disk at all
                Directory.CreateDirectory(Folder);
                // Written under another name and renamed when whole.
                using (var writer = new BinaryWriter(new FileStream(half, FileMode.CreateNew)))
                {
                    writer.Write(bytes.Length);
                    writer.Write(bytes);
                }
                lock (gate)
                {
                    if (asked == era)
                    {
                        File.Delete(file);
                        File.Move(half, file);
                        if (size >= 0) size += bytes.Length + 4;
                        if (size < 0 || size > Limit) Trim();
                        return;
                    }
                }
            }
            catch (IOException ex) { Complain(ex); }
            catch (UnauthorizedAccessException ex) { Complain(ex); }
            Delete(half);
        }

        // Counts the folder and, past the limit, removes the oldest files until a fifth of it is free.
        static void Trim()
        {
            var files = new DirectoryInfo(Folder).GetFiles();
            size = files.Sum(f => f.Length);
            if (size <= Limit) return;
            foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (size <= Limit / 5 * 4) break;
                if (Delete(file.FullName)) size -= file.Length;
            }
        }

        // Covers show what someone listens to, so they go when the saved pages do.
        public static void Clear()
        {
            lock (gate)
            {
                era++;
                size = -1;
                try
                {
                    if (Directory.Exists(Folder))
                        foreach (string file in Directory.GetFiles(Folder)) Delete(file);
                }
                catch (IOException ex) { Complain(ex); }
                catch (UnauthorizedAccessException ex) { Complain(ex); }
            }
        }

        static bool Delete(string file)
        {
            try { File.Delete(file); return true; }
            catch (IOException ex) { Complain(ex); }
            catch (UnauthorizedAccessException ex) { Complain(ex); }
            return false;
        }

        // Once per run: a full disk would otherwise fill the log with one line for every cover.
        static void Complain(Exception ex)
        {
            if (complained) return;
            complained = true;
            Log.Write(ex);
        }
    }
}
