// Reads the TIFF written by hpscan.exe and converts its rows (linear light) to gamma-encoded output on demand.
using System;
using System.IO;

namespace HpCommon
{
    /// <summary>
    /// The scanned TIFF written by hpscan (one uncompressed strip, 16 bits per sample, little-endian),
    /// converted on the fly to sRGB-encoded 8 or 16 bits per sample.
    /// </summary>
    public sealed class Img : IDisposable
    {
        // TIFF tags this reader uses (hpscan writes them; no other TIFFs are supported).
        private const ushort TagImageWidth = 256;
        private const ushort TagImageLength = 257;
        private const ushort TagStripOffsets = 273;
        private const ushort TagSamplesPerPixel = 277;
        private const ushort TagStripByteCounts = 279;
        private const ushort TagXResolution = 282;
        private const ushort TagYResolution = 283;

        // The first IFD offset sits right after the 2-byte byte-order mark and the 2-byte version.
        private const int IfdOffsetPosition = 4;

        // The pixel data starts right after the 8-byte header unless StripOffsets says otherwise.
        private const uint DefaultStripOffset = 8;

        private const int LutSize = 65536;

        // Linear -> sRGB lookup tables indexed by the 16-bit source sample, built once.
        private static ushort[] _lut16;
        private static byte[] _lut8;

        /// <summary>Image width in pixels.</summary>
        public int W;

        /// <summary>Image height in pixels (rows).</summary>
        public int H;

        /// <summary>Samples per pixel: 3 for colour, 1 for gray.</summary>
        public int Spp;

        /// <summary>Bytes per source row, including any padding the scanner engine adds.</summary>
        public int SrcBpl;

        /// <summary>Horizontal resolution in dpi.</summary>
        public int XRes;

        /// <summary>Vertical resolution in dpi.</summary>
        public int YRes;

        private long _dataOffset;
        private FileStream _stream;

        /// <summary>Builds the linear-to-sRGB tables on first use.</summary>
        private static void BuildLookupTables()
        {
            if (_lut16 != null)
            {
                return;
            }

            var table16 = new ushort[LutSize];
            var table8 = new byte[LutSize];
            for (int i = 0; i < LutSize; i++)
            {
                double linear = i / 65535.0;

                // The standard sRGB transfer function (linear toe below 0.0031308, 2.4 power above).
                double encoded = linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
                table16[i] = (ushort)Math.Round(Math.Min(1, encoded) * 65535);
                table8[i] = (byte)Math.Round(Math.Min(1, encoded) * 255);
            }

            _lut8 = table8;
            _lut16 = table16;
        }

        /// <summary>Opens the TIFF and reads its geometry. Throws if it is not an hpscan TIFF.</summary>
        /// <param name="path">The TIFF file; opened with sharing so the writer may still hold it.</param>
        public static Img Open(string path)
        {
            BuildLookupTables();
            var image = new Img();
            image._stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var reader = new BinaryReader(image._stream);
            image._stream.Position = IfdOffsetPosition;
            uint ifd = reader.ReadUInt32();
            image._stream.Position = ifd;
            int entryCount = reader.ReadUInt16();
            uint stripOffset = DefaultStripOffset;
            uint stripBytes = 0;
            uint xResOffset = 0;
            uint yResOffset = 0;
            image.Spp = 1;
            for (int i = 0; i < entryCount; i++)
            {
                // Each 12-byte entry: tag, type, count, value (inline value; offsets for the rationals).
                ushort tag = reader.ReadUInt16();
                reader.ReadUInt16();
                reader.ReadUInt32();
                uint value = reader.ReadUInt32();
                switch (tag)
                {
                    case TagImageWidth:
                        image.W = (int)value;
                        break;
                    case TagImageLength:
                        image.H = (int)value;
                        break;
                    case TagStripOffsets:
                        stripOffset = value;
                        break;
                    case TagSamplesPerPixel:
                        // A SHORT stored inline in a 4-byte field: only the low half is the value.
                        image.Spp = (int)(value & 0xFFFF);
                        break;
                    case TagStripByteCounts:
                        stripBytes = value;
                        break;
                    case TagXResolution:
                        xResOffset = value;
                        break;
                    case TagYResolution:
                        yResOffset = value;
                        break;
                }
            }

            image._dataOffset = stripOffset;
            image.SrcBpl = image.H > 0 ? (int)(stripBytes / (uint)image.H) : 0;

            // Resolutions are RATIONALs (numerator first; the denominator is always 1).
            image._stream.Position = xResOffset;
            image.XRes = (int)reader.ReadUInt32();
            image._stream.Position = yResOffset;
            image.YRes = (int)reader.ReadUInt32();

            if (image.W <= 0 || image.H <= 0 || image.SrcBpl < image.W * image.Spp * 2)
            {
                image.Dispose();
                throw new Exception("Unexpected TIFF from hpscan");
            }

            return image;
        }

        /// <summary>Closes the file.</summary>
        public void Dispose()
        {
            if (_stream != null)
            {
                _stream.Dispose();
                _stream = null;
            }
        }

        /// <summary>
        /// Converts n rows starting at row y0 to top-down RGB (or gray) at outBits per sample, outBpr bytes per row.
        /// Row padding in the destination is zero-filled.
        /// </summary>
        /// <param name="y0">First source row.</param>
        /// <param name="n">Number of rows.</param>
        /// <param name="dst">Destination buffer.</param>
        /// <param name="dOff">Offset of the first destination row in dst.</param>
        /// <param name="outBpr">Bytes per destination row.</param>
        /// <param name="outBits">8 or 16 bits per output sample.</param>
        public void ReadRows(int y0, int n, byte[] dst, int dOff, int outBpr, int outBits)
        {
            var src = new byte[(long)n * SrcBpl];
            _stream.Position = _dataOffset + (long)y0 * SrcBpl;
            int got = 0;
            while (got < src.Length)
            {
                int read = _stream.Read(src, got, src.Length - got);
                if (read <= 0)
                {
                    break;
                }

                got += read;
            }

            int samplesPerRow = W * Spp;
            for (int y = 0; y < n; y++)
            {
                int srcIndex = y * SrcBpl;
                int dstIndex = dOff + y * outBpr;
                if (outBits == 8)
                {
                    for (int x = 0; x < samplesPerRow; x++)
                    {
                        dst[dstIndex + x] = _lut8[src[srcIndex + 2 * x] | (src[srcIndex + 2 * x + 1] << 8)];
                    }
                }
                else
                {
                    for (int x = 0; x < samplesPerRow; x++)
                    {
                        ushort sample = _lut16[src[srcIndex + 2 * x] | (src[srcIndex + 2 * x + 1] << 8)];
                        dst[dstIndex + 2 * x] = (byte)sample;
                        dst[dstIndex + 2 * x + 1] = (byte)(sample >> 8);
                    }
                }

                for (int x = samplesPerRow * outBits / 8; x < outBpr; x++)
                {
                    dst[dstIndex + x] = 0;
                }
            }
        }
    }
}
