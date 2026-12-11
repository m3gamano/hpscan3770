// Writes a scan (hpscan's linear 16-bit TIFF) as TIFF, PNG, JPEG or a one-page PDF.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HpCommon;

namespace HpScanApp
{
    /// <summary>Turns hpscan's linear 16-bit TIFF into the chosen output file (gamma applied by Img).</summary>
    public static class Output
    {
        // Rows read from the source TIFF per call.
        private const int RowChunk = 256;

        // Resolution assumed when the source TIFF carries none.
        private const double DefaultDpi = 300;

        private const int JpegQuality = 92;

        // PDF user space is 72 units per inch.
        private const double PdfUnitsPerInch = 72.0;

        /// <summary>Converts the scan <paramref name="tif"/> into <paramref name="target"/>.</summary>
        /// <param name="tif">The source TIFF written by hpscan.</param>
        /// <param name="target">The output file path.</param>
        /// <param name="format">tif, tiff, png, jpg, jpeg or pdf (null means png).</param>
        /// <param name="bits">Bits per channel, 8 or 16; JPEG and PDF are always written as 8.</param>
        public static void Write(string tif, string target, string format, int bits)
        {
            format = (format ?? "png").ToLowerInvariant();
            if (format == "jpg")
            {
                format = "jpeg";
            }

            // These formats are 8 bit only.
            if (format == "jpeg" || format == "pdf")
            {
                bits = 8;
            }

            using (Img image = Img.Open(tif))
            {
                bool gray = image.Spp == 1;
                int bytesPerPixel = (gray ? 1 : 3) * (bits == 16 ? 2 : 1);
                int stride = image.W * bytesPerPixel;
                byte[] pixels = new byte[(long)stride * image.H];
                for (int y = 0; y < image.H; y += RowChunk)
                {
                    int rows = Math.Min(RowChunk, image.H - y);
                    image.ReadRows(y, rows, pixels, y * stride, stride, bits);
                }

                double dpiX = image.XRes > 0 ? image.XRes : DefaultDpi;
                double dpiY = image.YRes > 0 ? image.YRes : DefaultDpi;
                PixelFormat pixelFormat;
                if (gray)
                {
                    pixelFormat = bits == 16 ? PixelFormats.Gray16 : PixelFormats.Gray8;
                }
                else
                {
                    pixelFormat = bits == 16 ? PixelFormats.Rgb48 : PixelFormats.Rgb24;
                }

                BitmapSource source = BitmapSource.Create(image.W, image.H, dpiX, dpiY, pixelFormat, null, pixels, stride);
                BitmapEncoder encoder;
                if (format == "png")
                {
                    encoder = new PngBitmapEncoder();
                }
                else if (format == "tif" || format == "tiff")
                {
                    encoder = new TiffBitmapEncoder { Compression = TiffCompressOption.Zip };
                }
                else if (format == "jpeg" || format == "pdf")
                {
                    // The JPEG encoder wants Gray8 or Bgr24.
                    if (!gray)
                    {
                        source = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
                    }

                    source.Freeze();
                    byte[] jpeg = EncodeJpeg(source);
                    if (format == "pdf")
                    {
                        WritePdf(target, jpeg, image.W, image.H, dpiX, dpiY, gray);
                    }
                    else
                    {
                        File.WriteAllBytes(target, jpeg);
                    }

                    return;
                }
                else
                {
                    throw new InvalidOperationException("Unknown format " + format);
                }

                encoder.Frames.Add(BitmapFrame.Create(source));
                using (FileStream stream = File.Create(target))
                {
                    encoder.Save(stream);
                }
            }
        }

        private static byte[] EncodeJpeg(BitmapSource source)
        {
            JpegBitmapEncoder encoder = new JpegBitmapEncoder();
            encoder.QualityLevel = JpegQuality;
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (MemoryStream stream = new MemoryStream())
            {
                encoder.Save(stream);
                return stream.ToArray();
            }
        }

        /// <summary>Minimal single-page PDF holding one JPEG (DCTDecode).</summary>
        private static void WritePdf(string path, byte[] jpeg, int pixelWidth, int pixelHeight, double xDpi, double yDpi, bool gray)
        {
            // Page size in PDF units (the image fills the page).
            string width = (pixelWidth * PdfUnitsPerInch / xDpi).ToString("0.##", CultureInfo.InvariantCulture);
            string height = (pixelHeight * PdfUnitsPerInch / yDpi).ToString("0.##", CultureInfo.InvariantCulture);
            using (MemoryStream stream = new MemoryStream())
            {
                // Byte offset of each object, for the xref table.
                List<long> offsets = new List<long>();
                Action<string> put = text =>
                {
                    byte[] bytes = Encoding.ASCII.GetBytes(text);
                    stream.Write(bytes, 0, bytes.Length);
                };

                put("%PDF-1.4\n");
                offsets.Add(stream.Position);
                put("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
                offsets.Add(stream.Position);
                put("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
                offsets.Add(stream.Position);
                put("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + width + " " + height + "] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>\nendobj\n");
                offsets.Add(stream.Position);
                put("4 0 obj\n<< /Type /XObject /Subtype /Image /Width " + pixelWidth + " /Height " + pixelHeight + " /ColorSpace /" + (gray ? "DeviceGray" : "DeviceRGB") + " /BitsPerComponent 8 /Filter /DCTDecode /Length " + jpeg.Length + " >>\nstream\n");
                stream.Write(jpeg, 0, jpeg.Length);
                put("\nendstream\nendobj\n");
                string content = "q " + width + " 0 0 " + height + " 0 0 cm /Im0 Do Q";
                offsets.Add(stream.Position);
                put("5 0 obj\n<< /Length " + content.Length + " >>\nstream\n" + content + "\nendstream\nendobj\n");
                long xrefOffset = stream.Position;
                put("xref\n0 6\n0000000000 65535 f \n");
                foreach (long offset in offsets)
                {
                    put(offset.ToString("0000000000") + " 00000 n \n");
                }

                put("trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n" + xrefOffset + "\n%%EOF\n");
                File.WriteAllBytes(path, stream.ToArray());
            }
        }
    }
}
