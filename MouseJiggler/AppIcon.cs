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

  /// <summary>Largest image of the icon (256 px), for the About box.</summary>
  internal static Bitmap LargeBitmap ()
  {
    using var icon = Get (new Size (256, 256));
    return icon.ToBitmap ();
  }
}
