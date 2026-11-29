using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal static class BuildIcon
{
    private static void Main(string[] args)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var frames = Array.ConvertAll(sizes, Render);
        using (var writer = new BinaryWriter(File.Create(args[0])))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)sizes.Length);
            int offset = 6 + sizes.Length * 16;
            for (int i = 0; i < sizes.Length; i++)
            {
                writer.Write((byte)(sizes[i] % 256));
                writer.Write((byte)(sizes[i] % 256));
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(frames[i].Length);
                writer.Write(offset);
                offset += frames[i].Length;
            }
            foreach (byte[] frame in frames) writer.Write(frame);
        }
    }

    private static byte[] Render(int size)
    {
        using (var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (var graphics = Graphics.FromImage(bitmap))
        using (var edge = new SolidBrush(Color.White))
        using (var face = new SolidBrush(Color.FromArgb(24, 24, 24)))
        using (var tile = RoundedTile(1, 30, 7))
        using (var fill = RoundedTile(2.5f, 27, 5.5f))
        using (var white = ArrowPen(Color.WhiteSmoke))
        using (var silver = ArrowPen(Color.Silver))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(size / 32f, size / 32f);
            graphics.FillPath(edge, tile);
            graphics.FillPath(face, fill);
            graphics.DrawLine(white, 8, 11, 24, 11);
            graphics.DrawLines(white, new[] { new Point(20, 7), new Point(24, 11), new Point(20, 15) });
            graphics.DrawLine(silver, 24, 21, 8, 21);
            graphics.DrawLines(silver, new[] { new Point(12, 17), new Point(8, 21), new Point(12, 25) });
            if (size < 256) return BitmapFrame(bitmap);
            using (var png = new MemoryStream())
            {
                bitmap.Save(png, ImageFormat.Png);
                return png.ToArray();
            }
        }
    }

    private static byte[] BitmapFrame(Bitmap bitmap)
    {
        int size = bitmap.Width;
        int maskStride = ((size + 31) / 32) * 4;
        var mask = new byte[maskStride * size];
        using (var bytes = new MemoryStream())
        using (var writer = new BinaryWriter(bytes))
        {
            // BITMAPINFOHEADER. ICO height covers both the BGRA bitmap and 1-bit mask.
            writer.Write(40);
            writer.Write(size);
            writer.Write(2 * size);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            for (int i = 0; i < 6; i++) writer.Write(0);
            for (int row = 0; row < size; row++)
                for (int x = 0; x < size; x++)
                {
                    Color pixel = bitmap.GetPixel(x, size - 1 - row);
                    writer.Write(pixel.ToArgb());
                    if (pixel.A == 0) mask[row * maskStride + x / 8] |= (byte)(0x80 >> (x % 8));
                }
            writer.Write(mask);
            return bytes.ToArray();
        }
    }

    private static Pen ArrowPen(Color color)
    {
        return new Pen(color, 3.1f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
    }

    private static GraphicsPath RoundedTile(float start, float length, float radius)
    {
        float diameter = radius * 2;
        float end = start + length - diameter;
        var path = new GraphicsPath();
        path.AddArc(start, start, diameter, diameter, 180, 90);
        path.AddArc(end, start, diameter, diameter, 270, 90);
        path.AddArc(end, end, diameter, diameter, 0, 90);
        path.AddArc(start, end, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
