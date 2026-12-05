#region header

// Sempre Online - AppIcon.cs
// Loads the app's own icon (SempreOnline.ico, embedded) for the windows and the notification area.

#endregion

#region using

using System.Drawing;
using System.IO;
using System.Reflection;

#endregion

namespace ArkaneSystems.MouseJiggler;

internal static class AppIcon
{
  private const string ResourceName = "SempreOnline.ico";

  private static Stream Open () =>
      Assembly.GetExecutingAssembly ().GetManifestResourceStream (ResourceName)
      ?? throw new FileNotFoundException ("Embedded icon not found.", ResourceName);

  /// <summary>Icon at the requested size (Windows picks the closest image inside the .ico).</summary>
  internal static Icon Get (Size size)
  {
    using var stream = Open ();
    return new Icon (stream, size);
  }

  /// <summary>Gray version of the icon at the requested size, shown while the app is turned off.</summary>
  internal static Icon GetGray (Size size)
  {
    using var color = Get (size);
    using var source = color.ToBitmap ();
    using var gray = new Bitmap (source.Width, source.Height);
    using (var g = Graphics.FromImage (gray))
    {
      // Luminance grayscale, slightly lightened so it reads as "off".
      var matrix = new System.Drawing.Imaging.ColorMatrix (new[]
      {
        new[] { 0.30f, 0.30f, 0.30f, 0, 0 },
        new[] { 0.59f, 0.59f, 0.59f, 0, 0 },
        new[] { 0.11f, 0.11f, 0.11f, 0, 0 },
        new[] { 0f, 0, 0, 1, 0 },
        new[] { 0.12f, 0.12f, 0.12f, 0, 1 }
      });
      using var attributes = new System.Drawing.Imaging.ImageAttributes ();
      attributes.SetColorMatrix (matrix);
      g.DrawImage (source, new Rectangle (0, 0, source.Width, source.Height),
                   0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
    }

    var handle = gray.GetHicon ();
    try
    {
      using var temp = Icon.FromHandle (handle);
      return (Icon)temp.Clone ();
    }
    finally
    {
      _ = DestroyIcon (handle);
    }
  }

  [System.Runtime.InteropServices.DllImport ("user32.dll")]
  private static extern bool DestroyIcon (System.IntPtr handle);

  /// <summary>Largest image of the icon (256 px), for the About box.</summary>
  internal static Bitmap LargeBitmap ()
  {
    using var icon = Get (new Size (256, 256));
    return icon.ToBitmap ();
  }
}
