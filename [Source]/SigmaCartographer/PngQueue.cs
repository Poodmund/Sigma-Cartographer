using System;
using System.Collections.Concurrent;
using System.Threading;


namespace SigmaCartographerPlugin
{
    /// <summary> Compresses the files of one map on a thread of its own, because that takes longer than drawing them. </summary>
    internal sealed class PngQueue : IDisposable
    {
        sealed class File
        {
            internal string path;
        }

        readonly int width;
        readonly int height;
        readonly PngFormat format;
        readonly bool replace;
        readonly BlockingCollection<object> queue = new BlockingCollection<object>(64);
        readonly ConcurrentBag<byte[]> pool = new ConcurrentBag<byte[]>();
        readonly Thread thread;
        volatile bool cancelled = false;
        volatile Exception error = null;

        internal PngQueue(int width, int height, PngFormat format, bool replace)
        {
            this.replace = replace;
            this.width = width;
            this.height = height;
            this.format = format;

            thread = new Thread(Work) { IsBackground = true, Name = "SigmaCartographer PNG", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        internal void Start(string path)
        {
            Add(new File { path = path });
        }

        internal void WriteRow(byte[] pixels)
        {
            if (!pool.TryTake(out byte[] copy)) copy = new byte[width * format.PixelSize];
            Buffer.BlockCopy(pixels, 0, copy, 0, copy.Length);
            Add(copy);
        }

        void Add(object item)
        {
            while (!queue.TryAdd(item, 50))
                if (error != null || cancelled) break;

            if (error != null) throw new Exception(error.Message, error);
        }

        /// <summary> Waits until everything is on disk. </summary>
        internal void Finish()
        {
            queue.CompleteAdding();
            thread.Join();
            if (error != null) throw new Exception(error.Message, error);
        }

        void Work()
        {
            PngWriter png = null;

            try
            {
                int rows = 0;

                foreach (object item in queue.GetConsumingEnumerable())
                {
                    if (cancelled) break;

                    if (item is File file)
                    {
                        png = new PngWriter(file.path, width, height, format, replace);
                        rows = 0;
                        continue;
                    }

                    png.WriteRow((byte[])item);
                    pool.Add((byte[])item);

                    if (++rows < height) continue;

                    png.Finish();
                    png = null;
                }
            }
            catch (Exception e)
            {
                error = e;
            }
            finally
            {
                try { png?.Dispose(); }
                catch (Exception e) { error = error ?? e; }
            }
        }

        /// <summary> Throws away what isn't finished. Does nothing after Finish(). </summary>
        public void Dispose()
        {
            cancelled = true;
            if (!queue.IsAddingCompleted) queue.CompleteAdding();
            thread.Join(5000);
        }
    }
}
