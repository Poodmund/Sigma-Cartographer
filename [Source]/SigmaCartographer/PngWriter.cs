using System;
using System.IO;
using Ionic.Zlib;


namespace SigmaCartographerPlugin
{
    internal struct PngFormat
    {
        /// <summary> 1 for grayscale, 3 for RGB and 4 for RGBA. </summary>
        internal readonly int channels;
        /// <summary> 16 bits for each channel, instead of 8. </summary>
        internal readonly bool deep;

        internal PngFormat(int channels, bool deep)
        {
            this.channels = channels;
            this.deep = deep;
        }

        internal int PixelSize { get { return deep ? channels * 2 : channels; } }
    }

    /// <summary>
    /// Writes a PNG to disk one row at a time (top row first), so an image never has to fit in memory.
    /// The file is written as '.part' and only gets its real name once it is complete.
    /// Doesn't use Unity, so it's safe on a worker thread.
    /// </summary>
    internal sealed class PngWriter : IDisposable
    {
        static readonly byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
        static readonly uint[] crcTable = CreateCrcTable();

        readonly string path;
        readonly string tempPath;
        readonly bool replace;
        readonly int pixelSize;
        readonly int height;
        readonly int stride;

        FileStream file;
        ChunkStream chunks;
        ZlibStream zlib;

        byte[] previous;
        byte[] current;
        readonly byte[][] filtered = new byte[5][];
        int rows = 0;
        bool finished = false;

        internal PngWriter(string path, int width, int height, PngFormat format, bool replace)
        {
            this.replace = replace;
            this.path = path;
            this.height = height;
            pixelSize = format.PixelSize;
            tempPath = path + ".part";
            stride = width * pixelSize;

            previous = new byte[stride];
            current = new byte[stride];

            for (int i = 0; i < filtered.Length; i++)
            {
                filtered[i] = new byte[stride + 1];
                filtered[i][0] = (byte)i;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path));
            file = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
            file.Write(signature, 0, signature.Length);

            byte[] header = new byte[13];
            WriteInt(header, 0, (uint)width);
            WriteInt(header, 4, (uint)height);
            header[8] = (byte)(format.deep ? 16 : 8);
            header[9] = (byte)(format.channels == 4 ? 6 : format.channels == 3 ? 2 : 0);     // RGBA, RGB or grayscale
            WriteChunk(file, "IHDR", header, header.Length);

            chunks = new ChunkStream(file);
            zlib = new ZlibStream(chunks, CompressionMode.Compress, CompressionLevel.Default, true);
        }

        internal void WriteRow(byte[] row)
        {
            if (rows >= height) throw new InvalidOperationException("Too many rows for " + path);

            Buffer.BlockCopy(row, 0, current, 0, stride);
            zlib.Write(Filter(), 0, stride + 1);

            byte[] swap = previous;
            previous = current;
            current = swap;
            rows++;
        }

        internal void Finish()
        {
            if (rows != height) throw new InvalidOperationException("Only " + rows + " of " + height + " rows were written for " + path);

            zlib.Close();
            chunks.Flush();
            WriteChunk(file, "IEND", new byte[0], 0);
            file.Close();

            // Fails if there is a file with that name
            if (replace && File.Exists(path)) File.Delete(path);
            File.Move(tempPath, path);
            finished = true;
        }

        /// <summary> Without a call to Finish() first, this throws the partial file away. </summary>
        public void Dispose()
        {
            if (finished || file == null) return;

            file.Close();
            file = null;

            if (File.Exists(tempPath)) File.Delete(tempPath);
        }

        /// <summary> Tries each PNG filter and returns the row that is likely to compress best. </summary>
        byte[] Filter()
        {
            byte[] none = filtered[0], sub = filtered[1], up = filtered[2], average = filtered[3], paeth = filtered[4];
            long sumNone = 0, sumSub = 0, sumUp = 0, sumAverage = 0, sumPaeth = 0;

            for (int i = 0; i < stride; i++)
            {
                int value = current[i];
                int b = previous[i];
                int a = 0;
                int c = 0;

                if (i >= pixelSize)
                {
                    a = current[i - pixelSize];
                    c = previous[i - pixelSize];
                }

                int pa = b - c;
                int pb = a - c;
                int pc = pa + pb;
                if (pa < 0) pa = -pa;
                if (pb < 0) pb = -pb;
                if (pc < 0) pc = -pc;
                int predictor = pa <= pb && pa <= pc ? a : pb <= pc ? b : c;

                byte f0 = (byte)value;
                byte f1 = (byte)(value - a);
                byte f2 = (byte)(value - b);
                byte f3 = (byte)(value - ((a + b) >> 1));
                byte f4 = (byte)(value - predictor);

                none[i + 1] = f0;
                sub[i + 1] = f1;
                up[i + 1] = f2;
                average[i + 1] = f3;
                paeth[i + 1] = f4;

                sumNone += f0 < 128 ? f0 : 256 - f0;
                sumSub += f1 < 128 ? f1 : 256 - f1;
                sumUp += f2 < 128 ? f2 : 256 - f2;
                sumAverage += f3 < 128 ? f3 : 256 - f3;
                sumPaeth += f4 < 128 ? f4 : 256 - f4;
            }

            byte[] best = none;
            long sum = sumNone;
            if (sumSub < sum) { sum = sumSub; best = sub; }
            if (sumUp < sum) { sum = sumUp; best = up; }
            if (sumAverage < sum) { sum = sumAverage; best = average; }
            if (sumPaeth < sum) { best = paeth; }
            return best;
        }

        static void WriteInt(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        static void WriteChunk(Stream stream, string type, byte[] data, int length)
        {
            byte[] buffer = new byte[8];
            WriteInt(buffer, 0, (uint)length);
            for (int i = 0; i < 4; i++) buffer[4 + i] = (byte)type[i];
            stream.Write(buffer, 0, 8);
            stream.Write(data, 0, length);

            uint crc = Crc(Crc(0xffffffff, buffer, 4, 4), data, 0, length) ^ 0xffffffff;
            WriteInt(buffer, 0, crc);
            stream.Write(buffer, 0, 4);
        }

        static uint Crc(uint crc, byte[] data, int offset, int length)
        {
            for (int i = offset; i < offset + length; i++)
                crc = crcTable[(crc ^ data[i]) & 0xff] ^ (crc >> 8);

            return crc;
        }

        static uint[] CreateCrcTable()
        {
            uint[] table = new uint[256];

            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xedb88320 ^ (c >> 1) : c >> 1;
                table[n] = c;
            }

            return table;
        }

        /// <summary> Packs the compressed data into IDAT chunks. </summary>
        sealed class ChunkStream : Stream
        {
            readonly Stream target;
            readonly byte[] buffer = new byte[1 << 16];
            int count = 0;

            internal ChunkStream(Stream target)
            {
                this.target = target;
            }

            public override void Write(byte[] data, int offset, int length)
            {
                while (length > 0)
                {
                    int n = Math.Min(length, buffer.Length - count);
                    Buffer.BlockCopy(data, offset, buffer, count, n);
                    count += n;
                    offset += n;
                    length -= n;

                    if (count == buffer.Length) Flush();
                }
            }

            public override void Flush()
            {
                if (count == 0) return;

                WriteChunk(target, "IDAT", buffer, count);
                count = 0;
            }

            public override bool CanRead { get { return false; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return true; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override int Read(byte[] data, int offset, int length) { throw new NotSupportedException(); }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
        }
    }
}
