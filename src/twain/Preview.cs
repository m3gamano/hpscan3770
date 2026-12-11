// Persists the data source dialog's settings (the preview cache and area pane live in src\common\Preview.cs).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using HpCommon;

namespace HpTwain
{
    /// <summary>Loads and saves the data source dialog's last-used scan settings.</summary>
    public static class Prefs
    {
        // Slightly above the glass size (215.9 x 297.2 mm) to tolerate rounding in the saved file.
        private const double MaxRightMm = 215.95;
        private const double MaxBottomMm = 297.25;
        private const double MinAreaMm = 1;

        private const int PixelTypeGrey = 1;
        private const int PixelTypeColour = 2;
        private const int SixteenBit = 16;
        private const int EightBit = 8;

        /// <summary>Folder holding the settings file.</summary>
        public static string Dir
        {
            get { return Env.DataDir; }
        }

        private static string SettingsPath
        {
            get { return Path.Combine(Dir, "twain-settings"); }
        }

        /// <summary>
        /// Reads the saved settings into <paramref name="s"/>.
        /// </summary>
        /// <param name="s">Settings to update; left unchanged when the file is missing or invalid.</param>
        /// <returns>True when saved settings were applied.</returns>
        public static bool Load(Settings s)
        {
            try
            {
                if (!File.Exists(SettingsPath))
                {
                    return false;
                }

                CultureInfo culture = CultureInfo.InvariantCulture;
                var values = new Dictionary<string, string>();
                foreach (string line in File.ReadAllLines(SettingsPath))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0)
                    {
                        values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
                }

                Func<string, int, int> getInt = (name, fallback) =>
                {
                    string text;
                    int parsed;
                    if (values.TryGetValue(name, out text) && int.TryParse(text, NumberStyles.Integer, culture, out parsed))
                    {
                        return parsed;
                    }

                    return fallback;
                };
                Func<string, double, double> getDouble = (name, fallback) =>
                {
                    string text;
                    double parsed;
                    if (values.TryGetValue(name, out text) && double.TryParse(text, NumberStyles.Float, culture, out parsed))
                    {
                        return parsed;
                    }

                    return fallback;
                };

                double left = getDouble("L", s.L);
                double top = getDouble("T", s.T);
                double right = getDouble("R", s.R);
                double bottom = getDouble("B", s.B);

                // Reject an area that is empty or outside the glass; the defaults stay in force.
                if (right - left < MinAreaMm || bottom - top < MinAreaMm || left < 0 || top < 0
                    || right > MaxRightMm || bottom > MaxBottomMm)
                {
                    return false;
                }

                int[] snapped = Dpi.Snap(getInt("XRes", s.XRes), getInt("YRes", s.YRes));
                s.XRes = snapped[0];
                s.YRes = snapped[1];

                int pixelType = getInt("PixelType", s.PixelType);
                s.PixelType = pixelType == PixelTypeGrey ? PixelTypeGrey : PixelTypeColour;
                s.Bits = getInt("Bits", s.Bits) == SixteenBit ? SixteenBit : EightBit;
                s.Size = getInt("Size", s.Size);
                s.L = left;
                s.T = top;
                s.R = right;
                s.B = bottom;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Writes <paramref name="s"/> to the settings file; failures are only logged.</summary>
        /// <param name="s">Settings to save.</param>
        public static void Save(Settings s)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                CultureInfo culture = CultureInfo.InvariantCulture;
                File.WriteAllText(
                    SettingsPath,
                    "XRes=" + s.XRes
                    + "\r\nYRes=" + s.YRes
                    + "\r\nPixelType=" + s.PixelType
                    + "\r\nBits=" + s.Bits
                    + "\r\nSize=" + s.Size
                    + "\r\nL=" + s.L.ToString("F2", culture)
                    + "\r\nT=" + s.T.ToString("F2", culture)
                    + "\r\nR=" + s.R.ToString("F2", culture)
                    + "\r\nB=" + s.B.ToString("F2", culture)
                    + "\r\n");
            }
            catch (Exception ex)
            {
                Ds.Log("prefs save: " + ex.Message);
            }
        }
    }
}
