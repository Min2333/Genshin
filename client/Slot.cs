using System;
using System.Drawing;
internal static class HeaderSlot {
 public static Rectangle Compute(int widthPx,int heightPx,uint dpi){
  if(dpi<72||dpi>384||widthPx<=0||heightPx<=0)return Rectangle.Empty;
  double s=dpi/96.0;
  double w=widthPx/s;
  if(w<962 || heightPx/s<400)return Rectangle.Empty;
  bool small=w<1012;
  return new Rectangle((int)Math.Round((small?616:624)*s),(int)Math.Round(16*s),
       (int)Math.Round((small?32:80)*s),(int)Math.Round(30*s));
 }
}
