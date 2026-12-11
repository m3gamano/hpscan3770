// Stand-in for hpscan.exe (no scanner needed): writes a 16-bit TIFF with the same layout. HPSCAN_EXE points here.
// The picture is a function of the position on the glass (--x/--y in mm), so the area is visible:
// red grows to the right, green downwards, blue is a 20 mm chequerboard. Grey: a diagonal ramp.
using System;
using System.Globalization;
using System.IO;
using System.Threading;

/// <summary>
/// Fake scanner command line tool: accepts the hpscan.exe options the TWAIN source passes and writes a synthetic TIFF.
/// </summary>
internal static class FakeScan
{
    // Size of the flatbed glass in mm; the colour ramps run from 0 to full scale over it.
    private const double GlassWidthMm = 215.9;
    private const double GlassHeightMm = 297.2;
    private const double MmPerInch = 25.4;
    private const double ChequerSizeMm = 20;

    private const ushort FullScale = 65535;
    private const ushort ChequerLight = 45000;
    private const ushort ChequerDark = 15000;

    private const int BytesPerSample = 2;
    private const int SamplesColor = 3;
    private const int SamplesGray = 1;

    // TIFF header and field types.
    private const ushort TiffTypeShort = 3;
    private const ushort TiffTypeLong = 4;
    private const ushort TiffTypeRational = 5;
    private const ushort TiffMagic = 42;
    private const int TiffHeaderSize = 8;
    private const int TiffDirectoryEntrySize = 12;

    // TIFF tags written in the directory.
    private const ushort TagImageWidth = 256;
    private const ushort TagImageLength = 257;
    private const ushort TagBitsPerSample = 258;
    private const ushort TagCompression = 259;
    private const ushort TagPhotometric = 262;
    private const ushort TagStripOffsets = 273;
    private const ushort TagSamplesPerPixel = 277;
    private const ushort TagRowsPerStrip = 278;
    private const ushort TagStripByteCounts = 279;
    private const ushort TagXResolution = 282;
    private const ushort TagYResolution = 283;

    private const int DirectoryEntryCount = 11;
    private const int ProgressStepCount = 10;
    private const int ProgressStepSleepMs = 50;

    /// <summary>Parses the options, writes the TIFF named by the first argument and prints progress.</summary>
    /// <param name="args">Output path followed by --w, --h, --x, --y, --xdpi, --ydpi, --mode and --cancel-file options.</param>
    /// <returns>0 on success, 1 when the cancel file appeared.</returns>
    private static int Main(string[] args)
    {
        double widthMm = 0;
        double heightMm = 0;
        double originXMm = 0;
        double originYMm = 0;
        int xDpi = 300;
        int yDpi = 0;
        int samplesPerPixel = SamplesColor;
        string cancelFile = null;
        CultureInfo invariant = CultureInfo.InvariantCulture;

        // Each option is followed by its value, so the last argument is never an option name.
        for (int i = 1; i < args.Length - 1; i++)
        {
            string value = args[i + 1];
            if (args[i] == "--w")
            {
                widthMm = double.Parse(value, invariant);
            }

            if (args[i] == "--h")
            {
                heightMm = double.Parse(value, invariant);
            }

            if (args[i] == "--x")
            {
                originXMm = double.Parse(value, invariant);
            }

            if (args[i] == "--y")
            {
                originYMm = double.Parse(value, invariant);
            }

            if (args[i] == "--xdpi")
            {
                xDpi = int.Parse(value);
            }

            if (args[i] == "--ydpi")
            {
                yDpi = int.Parse(value);
            }

            if (args[i] == "--mode" && value == "gray")
            {
                samplesPerPixel = SamplesGray;
            }

            if (args[i] == "--cancel-file")
            {
                cancelFile = value;
            }
        }

        int width = (int)Math.Round(widthMm / MmPerInch * xDpi);
        if (yDpi == 0)
        {
            yDpi = xDpi;
        }

        int height = (int)Math.Round(heightMm / MmPerInch * yDpi);

        WriteTiff(args[0], width, height, samplesPerPixel, xDpi, yDpi, originXMm, originYMm);

        for (int percent = ProgressStepCount; percent <= 100; percent += ProgressStepCount)
        {
            if (cancelFile != null && File.Exists(cancelFile))
            {
                return 1;
            }

            Console.WriteLine(percent + "%");
            Thread.Sleep(ProgressStepSleepMs);
        }

        Console.WriteLine("Saved: " + args[0]);
        return 0;
    }

    /// <summary>Writes the picture as an uncompressed 16-bit little-endian TIFF with a single strip.</summary>
    private static void WriteTiff(
        string path,
        int width,
        int height,
        int samplesPerPixel,
        int xDpi,
        int yDpi,
        double originXMm,
        double originYMm)
    {
        int bytesPerLine = width * samplesPerPixel * BytesPerSample;

        using (FileStream file = File.Create(path))
        {
            BinaryWriter writer = new BinaryWriter(file);

            // "II" little-endian header; the directory offset is patched in once the pixels are written.
            writer.Write(new byte[] { 0x49, 0x49, (byte)TiffMagic, 0 });
            writer.Write(0u);

            byte[] row = new byte[bytesPerLine];
            for (int y = 0; y < height; y++)
            {
                double yMm = originYMm + y * MmPerInch / yDpi;
                for (int x = 0; x < width; x++)
                {
                    double xMm = originXMm + x * MmPerInch / xDpi;
                    FillPixel(row, x, samplesPerPixel, xMm, yMm);
                }

                writer.Write(row);
            }

            uint directoryOffset = (uint)file.Position;
            writer.Write((ushort)DirectoryEntryCount);
            WriteEntry(writer, TagImageWidth, TiffTypeLong, 1, (uint)width);
            WriteEntry(writer, TagImageLength, TiffTypeLong, 1, (uint)height);
            WriteEntry(writer, TagBitsPerSample, TiffTypeShort, 1, 16);
            WriteEntry(writer, TagCompression, TiffTypeShort, 1, 1); // 1 = no compression
            WriteEntry(writer, TagPhotometric, TiffTypeShort, 1, (ushort)(samplesPerPixel == SamplesColor ? 2 : 1)); // 2 = RGB, 1 = BlackIsZero
            WriteEntry(writer, TagStripOffsets, TiffTypeLong, 1, TiffHeaderSize);
            WriteEntry(writer, TagSamplesPerPixel, TiffTypeShort, 1, (uint)samplesPerPixel);
            WriteEntry(writer, TagRowsPerStrip, TiffTypeLong, 1, (uint)height);
            WriteEntry(writer, TagStripByteCounts, TiffTypeLong, 1, (uint)(bytesPerLine * height));

            // The two resolution rationals follow the directory: two more entries plus the next-IFD pointer.
            long resolutionOffset = file.Position + TiffDirectoryEntrySize * 2 + 4;
            WriteEntry(writer, TagXResolution, TiffTypeRational, 1, (uint)resolutionOffset);
            WriteEntry(writer, TagYResolution, TiffTypeRational, 1, (uint)(resolutionOffset + 8));
            writer.Write(0u); // no next IFD
            writer.Write((uint)xDpi);
            writer.Write(1u);
            writer.Write((uint)yDpi);
            writer.Write(1u);

            file.Position = 4;
            writer.Write(directoryOffset);
        }
    }

    /// <summary>Computes the pixel for a glass position and stores it into the row buffer (little-endian 16-bit samples).</summary>
    private static void FillPixel(byte[] row, int x, int samplesPerPixel, double xMm, double yMm)
    {
        ushort red;
        ushort green;
        ushort blue;
        if (samplesPerPixel == SamplesGray)
        {
            red = (ushort)(Math.Min(1, (xMm / GlassWidthMm + yMm / GlassHeightMm) / 2) * FullScale);
            green = red;
            blue = red;
        }
        else
        {
            red = (ushort)(Math.Min(1, xMm / GlassWidthMm) * FullScale);
            green = (ushort)(Math.Min(1, yMm / GlassHeightMm) * FullScale);
            bool evenCell = (((int)(xMm / ChequerSizeMm) + (int)(yMm / ChequerSizeMm)) & 1) == 0;
            blue = evenCell ? ChequerLight : ChequerDark;
        }

        int offset = x * samplesPerPixel * BytesPerSample;
        row[offset] = (byte)red;
        row[offset + 1] = (byte)(red >> 8);
        if (samplesPerPixel == SamplesColor)
        {
            row[offset + 2] = (byte)green;
            row[offset + 3] = (byte)(green >> 8);
            row[offset + 4] = (byte)blue;
            row[offset + 5] = (byte)(blue >> 8);
        }
    }

    /// <summary>Writes one 12-byte TIFF directory entry.</summary>
    private static void WriteEntry(BinaryWriter writer, ushort tag, ushort type, uint count, uint value)
    {
        writer.Write(tag);
        writer.Write(type);
        writer.Write(count);
        writer.Write(value);
    }
}
