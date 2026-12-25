// Иконка лампы для трея и окна: рисуется кодом. C# 5.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace LightBar
{
    static class AppIcon
    {
        public static Icon Create(bool on)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                if (on)
                {
                    using (LinearGradientBrush glow = new LinearGradientBrush(new Rectangle(4, 10, 24, 20), Color.FromArgb(220, 255, 214, 140), Color.FromArgb(0, 255, 214, 140), 90f))
                        g.FillPolygon(glow, new[] { new Point(7, 11), new Point(25, 11), new Point(31, 30), new Point(1, 30) });
                }
                using (GraphicsPath p = RoundRect(new Rectangle(2, 3, 28, 8), 4))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 40, 40, 44)))
                    g.FillPath(b, p);
                using (SolidBrush b = new SolidBrush(on ? Color.FromArgb(255, 255, 230, 180) : Color.FromArgb(255, 110, 110, 110)))
                    g.FillRectangle(b, 5, 9, 22, 2);
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        static GraphicsPath RoundRect(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, rad * 2, rad * 2, 180, 90);
            p.AddArc(r.Right - rad * 2, r.Y, rad * 2, rad * 2, 270, 90);
            p.AddArc(r.Right - rad * 2, r.Bottom - rad * 2, rad * 2, rad * 2, 0, 90);
            p.AddArc(r.X, r.Bottom - rad * 2, rad * 2, rad * 2, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
