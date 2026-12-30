using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
class MakeIcon {
    static byte[] Layer(int px) {
        using (Bitmap bmp=new Bitmap(px,px,PixelFormat.Format32bppArgb))
        using (Graphics g=Graphics.FromImage(bmp))
        using (GraphicsPath back=new GraphicsPath())
        using (var ms=new MemoryStream()) {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.ScaleTransform(px/256f,px/256f);
            back.AddArc(8,8,108,108,180,90);back.AddArc(140,8,108,108,270,90);
            back.AddArc(140,140,108,108,0,90);back.AddArc(8,140,108,108,90,90);back.CloseFigure();
            using (var fill=new LinearGradientBrush(new Point(15,25),new Point(180,260),Color.FromArgb(20,89,105),Color.FromArgb(6,16,44)))g.FillPath(fill,back);
            using(var border=new Pen(Color.FromArgb(60,148,174),3))g.DrawPath(border,back);
            g.TranslateTransform(128,128);
            g.RotateTransform(-32);
            using(var light=new LinearGradientBrush(new Point(-106,-4),new Point(96,-30),Color.FromArgb(80,254,201),Color.FromArgb(156,226,255)))
            using(var pen=new Pen(light,px<32?18:13)){
                pen.StartCap=LineCap.Round;pen.EndCap=LineCap.Round;
                g.DrawArc(pen,-104,-43,208,86,-16,246);
                g.DrawArc(pen,-104,-43,208,86,247,62);
                g.FillEllipse(light,-32,-32,64,64);
            }
            using(var brush=new SolidBrush(Color.FromArgb(230,255,251)))g.FillEllipse(brush,70,-39,36,36);
            g.RotateTransform(32);
            if(px>=28){
                using(var mint=new SolidBrush(Color.FromArgb(136,244,215)))g.FillEllipse(mint,33,31,73,73);
                using(var numeral=new Pen(Color.FromArgb(6,33,49),8)){
                    numeral.StartCap=LineCap.Round;numeral.EndCap=LineCap.Round;
                    g.DrawBezier(numeral,59,52,80,39,89,64,69,66);
                    g.DrawBezier(numeral,69,66,92,67,82,94,57,82);
                }
            }else using(var mint=new SolidBrush(Color.FromArgb(114,247,201)))g.FillEllipse(mint,48,47,50,50);
            bmp.Save(ms,ImageFormat.Png);return ms.ToArray();
        }
    }
    static void Main(string[] args) {
        int[] sizes={16,20,24,32,40,48,64,128,256};
        var data=new List<byte[]>();
        using (var file=new BinaryWriter(File.Create(args[0]))) {
            file.Write((short)0);file.Write((short)1);file.Write((short)sizes.Length);
            int off=6+16*sizes.Length;
            foreach(int n in sizes){
                byte[] bytes=Layer(n);data.Add(bytes);
                file.Write((byte)n);file.Write((byte)n);file.Write((short)0);file.Write((short)1);
                file.Write((short)32);file.Write(bytes.Length);file.Write(off);off+=bytes.Length;
            }
            foreach(var bytes in data)file.Write(bytes);
        }
    }
}
