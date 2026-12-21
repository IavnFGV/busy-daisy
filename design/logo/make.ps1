# Перекрашивает исходные логотипы. Формы и надписи берёт из версии до смены цвета.
param([string]$SourceRevision = 'e3ce63ed7368f99e7428e493519151ade418b8d3')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$archive = Join-Path ([IO.Path]::GetTempPath()) "steno-logo-$([guid]::NewGuid()).zip"
$icon = 'overlay/HandySteno.Overlay/app.ico'

Add-Type -AssemblyName System.Drawing, System.IO.Compression.FileSystem
Add-Type -ReferencedAssemblies System.Drawing @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

public static class StenoLogo
{
    private struct Rgb
    {
        public readonly double R, G, B;
        public Rgb(double r, double g, double b) { R = r; G = g; B = b; }
        public Rgb(Color color) : this(color.R, color.G, color.B) { }
        public static Rgb operator +(Rgb a, Rgb b) { return new Rgb(a.R+b.R, a.G+b.G, a.B+b.B); }
        public static Rgb operator -(Rgb a, Rgb b) { return new Rgb(a.R-b.R, a.G-b.G, a.B-b.B); }
        public static Rgb operator *(Rgb a, double s) { return new Rgb(a.R*s, a.G*s, a.B*s); }
        public double Dot(Rgb b) { return R*b.R + G*b.G + B*b.B; }
        public Color WithAlpha(int a) { return Color.FromArgb(a, Byte(R), Byte(G), Byte(B)); }
        private static int Byte(double v) { return (int)Math.Round(Math.Min(255, Math.Max(0, v))); }
    }

    private static double Unit(double v) { return Math.Min(1, Math.Max(0, v)); }

    private static byte[] Png(Stream source, string name, bool iconTile)
    {
        bool banner = name == "handysteno-github-banner.png";
        bool dark = banner || name == "handysteno-horizontal-dark.png";
        var oldStart = dark ? new Rgb(255, 122, 61) : new Rgb(214, 63, 0);
        var oldEnd = dark ? new Rgb(255, 156, 203) : new Rgb(173, 31, 105);
        var newStart = new Rgb(43, 70, 196);
        var newEnd = new Rgb(0, 128, 140);
        var gradient = oldEnd - oldStart;
        var replacement = newEnd - newStart;
        using (var image = new Bitmap(source))
        using (var png = new MemoryStream())
        {
            var background = image.GetPixel(banner ? 0 : image.Width / 2, banner ? 0 : image.Height / 2);
            var bg = new Rgb(background);
            var baseVector = oldStart - bg;
            var gg = gradient.Dot(gradient);
            var bb = baseVector.Dot(baseVector);
            var bgDot = baseVector.Dot(gradient);
            var determinant = bb * gg - bgDot * bgDot;
            // Text is outside the colored mark, and the tile's rounded edge is outside its inset.
            int inset = iconTile ? image.Width / 10 : 0;
            int right = banner ? image.Width * 3 / 8 :
                name.StartsWith("handysteno-horizontal") ? image.Width * 7 / 25 : image.Width - inset;
            for (int y = inset; y < image.Height - inset; y++)
            for (int x = inset; x < right; x++)
            {
                var pixel = image.GetPixel(x, y);
                if (pixel.A == 0) continue;
                var rgb = new Rgb(pixel);
                if (banner || iconTile)
                {
                    if (pixel.ToArgb() == background.ToArgb()) continue;
                    // Recover coverage and gradient position for pixels blended into the background.
                    var delta = rgb - bg;
                    var coverage = Unit((delta.Dot(baseVector) * gg - delta.Dot(gradient) * bgDot) / determinant);
                    if (coverage == 0) continue;
                    var along = Unit((delta.Dot(gradient) / coverage - bgDot) / gg);
                    image.SetPixel(x, y, (bg + (newStart + replacement * along - bg) * coverage).WithAlpha(pixel.A));
                }
                else
                {
                    var along = Unit((rgb - oldStart).Dot(gradient) / gg);
                    image.SetPixel(x, y, (newStart + replacement * along).WithAlpha(pixel.A));
                }
            }
            image.Save(png, ImageFormat.Png);
            return png.ToArray();
        }
    }

    // Small sizes have no tile. The colors and bold rays are seen on a dark and on a light taskbar alike;
    // the same shape is drawn by overlay/HandySteno.Overlay/AppIcon.cs in the colors of the settings.
    private static byte[] Small(int size)
    {
        var rays = new[] {
            new[] {8,1.65f, 8,4.2f}, new[] {12,3.03f, 11.09f,4.14f}, new[] {14.17f,6.91f, 12.75f,7.16f},
            new[] {13.41f,11.13f, 11.35f,9.94f}, new[] {10.14f,13.87f, 9.63f,12.47f}, new[] {5.86f,13.87f, 6.37f,12.47f},
            new[] {4.65f,9.94f, 2.59f,11.13f, 1.77f,12.52f}, new[] {1.83f,6.91f, 3.25f,7.16f}, new[] {4,3.03f, 4.91f,4.14f} };
        using (var image = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (var canvas = Graphics.FromImage(image))
        using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(new PointF(0, 0), new PointF(16, 0),
            Color.FromArgb(0x5B, 0x78, 0xF0), Color.FromArgb(0x0F, 0x93, 0xA0)))
        using (var pen = new Pen(brush, 1.85f))
        using (var png = new MemoryStream())
        {
            pen.StartCap = pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
            pen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
            canvas.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            canvas.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            canvas.ScaleTransform(size / 16f, size / 16f);
            foreach (var ray in rays)
            {
                var points = new PointF[ray.Length / 2];
                for (int i = 0; i < points.Length; i++) points[i] = new PointF(ray[2 * i], ray[2 * i + 1]);
                canvas.DrawLines(pen, points);
            }
            image.Save(png, ImageFormat.Png);
            return png.ToArray();
        }
    }

    public static void WritePng(Stream source, string target)
    {
        var name = Path.GetFileName(target);
        File.WriteAllBytes(target, Png(source, name, name == "handysteno-app-icon.png"));
    }

    public static void WriteIco(byte[] input, string target)
    {
        int count = BitConverter.ToUInt16(input, 4);
        int offset = 6 + 16 * count;
        var directory = new byte[offset];
        Array.Copy(input, directory, offset);
        var frames = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            int entry = 6 + 16 * i;
            int length = BitConverter.ToInt32(input, entry + 8);
            int start = BitConverter.ToInt32(input, entry + 12);
            bool tile = input[entry] == 0 || input[entry] >= 64;
            using (var frame = new MemoryStream(input, start, length))
                frames[i] = tile ? Png(frame, "", true) : Small(input[entry]);
            BitConverter.GetBytes(frames[i].Length).CopyTo(directory, entry + 8);
            BitConverter.GetBytes(offset).CopyTo(directory, entry + 12);
            offset += frames[i].Length;
        }
        using (var file = File.Create(target))
        {
            file.Write(directory, 0, directory.Length);
            foreach (var frame in frames) file.Write(frame, 0, frame.Length);
        }
    }
}
'@

try {
    git -C $root archive --format=zip --output=$archive $SourceRevision -- design/logo $icon
    if ($LASTEXITCODE) { throw 'Не удалось прочитать исходные логотипы из истории Git.' }
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($entry in $zip.Entries) {
            if ($entry.Name -like '*.png' -and $entry.Name -ne 'handysteno-monochrome.png') {
                $stream = $entry.Open()
                try {
                    $png = [IO.MemoryStream]::new()
                    try {
                        $stream.CopyTo($png)
                        $png.Position = 0
                        [StenoLogo]::WritePng($png, (Join-Path $PSScriptRoot $entry.Name))
                    } finally { $png.Dispose() }
                } finally { $stream.Dispose() }
            }
        }
        $reader = [IO.StreamReader]::new($zip.GetEntry('design/logo/handysteno-small.svg').Open())
        try {
            $svg = $reader.ReadToEnd().Replace('#D63F00', '#2B46C4').Replace('#AD1F69', '#00808C')
            [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'handysteno-small.svg'), $svg)
        } finally { $reader.Dispose() }
        $stream = $zip.GetEntry($icon).Open()
        try {
            $ico = [IO.MemoryStream]::new()
            try {
                $stream.CopyTo($ico)
                [StenoLogo]::WriteIco($ico.ToArray(), (Join-Path $root $icon))
            } finally { $ico.Dispose() }
        } finally { $stream.Dispose() }
    } finally { $zip.Dispose() }
} finally {
    if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive }
}
