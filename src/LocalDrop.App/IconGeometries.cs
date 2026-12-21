using System.Windows.Media;

namespace LocalDrop.App;

public static class IconGeometries
{
    // Each subpath that starts with a relative "m" in the original Lucide SVG is a separate
    // <path> element, so its coordinates are relative to (0,0). Geometry.Parse treats a
    // second "m" as relative to the end of the previous subpath, which used to push whole
    // parts of the icon outside the 24x24 box (the X only had one stroke, the down arrow
    // had no visible head). Every secondary subpath here starts with an absolute "M".
    public static readonly Geometry ArrowRightLeft = Geometry.Parse("m16 3 4 4-4 4 M20 7H4 M8 21l-4-4 4-4 M4 17h16");
    public static readonly Geometry ArrowLeftRight = Geometry.Parse("M8 3 4 7l4 4 M4 7h16 M16 21l4-4-4-4 M20 17H4");
    public static readonly Geometry Upload = Geometry.Parse("M12 3v12 M17 8l-5-5-5 5 M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4");
    public static readonly Geometry Download = Geometry.Parse("M12 15V3 M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4 M7 10l5 5 5-5");
    public static readonly Geometry File = Geometry.Parse("M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z M14 2v5a1 1 0 0 0 1 1h5");
    public static readonly Geometry FileText = Geometry.Parse("M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z M14 2v5a1 1 0 0 0 1 1h5 M10 9H8 M16 13H8 M16 17H8");
    public static readonly Geometry X = Geometry.Parse("M18 6 6 18 M6 6l12 12");
    public static readonly Geometry Copy = Geometry.Parse("M 10 8 H 20 A 2 2 0 0 1 22 10 V 20 A 2 2 0 0 1 20 22 H 10 A 2 2 0 0 1 8 20 V 10 A 2 2 0 0 1 10 8 Z M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2");
    public static readonly Geometry Eye = Geometry.Parse("M2.062 12.348a1 1 0 0 1 0-.696 10.75 10.75 0 0 1 19.876 0 1 1 0 0 0 0 .696 10.75 10.75 0 0 1-19.876 0 M 9 12 A 3 3 0 1 0 15 12 A 3 3 0 1 0 9 12 Z");
    public static readonly Geometry Check = Geometry.Parse("M20 6 9 17l-5-5");
    public static readonly Geometry Lock = Geometry.Parse("M 5 11 H 19 A 2 2 0 0 1 21 13 V 20 A 2 2 0 0 1 19 22 H 5 A 2 2 0 0 1 3 20 V 13 A 2 2 0 0 1 5 11 Z M7 11V7a5 5 0 0 1 10 0v4");
    public static readonly Geometry Inbox = Geometry.Parse("M 22 12 L 16 12 L 14 15 L 10 15 L 8 12 L 2 12 M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11");
    public static readonly Geometry WifiOff = Geometry.Parse("M12 20h.01 M8.5 16.429a5 5 0 0 1 7 0 M5 12.859a10 10 0 0 1 5.17-2.69 M19 12.859a10 10 0 0 0-2.007-1.523 M2 8.82a15 15 0 0 1 4.177-2.643 M22 8.82a15 15 0 0 0-11.288-3.764 M2 2l20 20");
    public static readonly Geometry Wifi = Geometry.Parse("M12 20h.01 M2 8.82a15 15 0 0 1 20 0 M5 12.859a10 10 0 0 1 14 0 M8.5 16.429a5 5 0 0 1 7 0");
    public static readonly Geometry ShieldCheck = Geometry.Parse("M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z M9 12l2 2 4-4");
    public static readonly Geometry CircleAlert = Geometry.Parse("M 2 12 A 10 10 0 1 0 22 12 A 10 10 0 1 0 2 12 Z M 12 8 L 12 12 M 12 16 L 12.01 16");
    public static readonly Geometry CircleCheck = Geometry.Parse("M 2 12 A 10 10 0 1 0 22 12 A 10 10 0 1 0 2 12 Z M16 9l-5.5 5.5L8 12");
    public static readonly Geometry Trash2 = Geometry.Parse("M10 11v6 M14 11v6 M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6 M3 6h18 M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2");
    public static readonly Geometry FolderOpen = Geometry.Parse("m6 14 1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2");
    public static readonly Geometry Folder = Geometry.Parse("M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z");
    public static readonly Geometry RefreshCw = Geometry.Parse("M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8 M21 3v5h-5 M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16 M8 16H3v5");
    public static readonly Geometry RotateCw = Geometry.Parse("M21 12a9 9 0 1 1-9-9c2.52 0 4.93 1 6.74 2.74L21 8 M21 3v5h-5");
    public static readonly Geometry RotateCcw = Geometry.Parse("M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8 M3 3v5h5");
    public static readonly Geometry Plus = Geometry.Parse("M5 12h14 M12 5v14");
    public static readonly Geometry Send = Geometry.Parse("M10.03 15.76a3 3 0 0 0-1.8-1.8l-5.71-2.08a1 1 0 0 1 .1-1.8l17-7a1 1 0 0 1 1.3 1.3l-7 17a1 1 0 0 1-1.86-.04z M20.7 3.3 9.34 14.66");
    public static readonly Geometry ArrowUp = Geometry.Parse("m5 12 7-7 7 7 M12 19V5");
    public static readonly Geometry ArrowDown = Geometry.Parse("M12 5v14 M19 12l-7 7-7-7");
    public static readonly Geometry Clipboard = Geometry.Parse("M 9 2 H 15 A 1 1 0 0 1 16 3 V 5 A 1 1 0 0 1 15 6 H 9 A 1 1 0 0 1 8 5 V 3 A 1 1 0 0 1 9 2 Z M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2");
    public static readonly Geometry ExternalLink = Geometry.Parse("M15 3h6v6 M10 14 21 3 M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6");
    public static readonly Geometry Settings = Geometry.Parse("M9.671 4.136a2.34 2.34 0 0 1 4.659 0 2.34 2.34 0 0 0 3.319 1.915 2.34 2.34 0 0 1 2.33 4.033 2.34 2.34 0 0 0 0 3.831 2.34 2.34 0 0 1-2.33 4.033 2.34 2.34 0 0 0-3.319 1.915 2.34 2.34 0 0 1-4.659 0 2.34 2.34 0 0 0-3.32-1.915 2.34 2.34 0 0 1-2.33-4.033 2.34 2.34 0 0 0 0-3.831A2.34 2.34 0 0 1 6.35 6.051a2.34 2.34 0 0 0 3.319-1.915 M 9 12 A 3 3 0 1 0 15 12 A 3 3 0 1 0 9 12 Z");
    public static readonly Geometry HardDrive = Geometry.Parse("M10 16h.01 M2.212 11.577a2 2 0 0 0-.212.896V18a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-5.527a2 2 0 0 0-.212-.896L18.55 5.11A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z M21.946 12.013H2.054 M6 16h.01");
    public static readonly Geometry QrCode = Geometry.Parse("M 4 3 H 7 A 1 1 0 0 1 8 4 V 7 A 1 1 0 0 1 7 8 H 4 A 1 1 0 0 1 3 7 V 4 A 1 1 0 0 1 4 3 Z M 17 3 H 20 A 1 1 0 0 1 21 4 V 7 A 1 1 0 0 1 20 8 H 17 A 1 1 0 0 1 16 7 V 4 A 1 1 0 0 1 17 3 Z M 4 16 H 7 A 1 1 0 0 1 8 17 V 20 A 1 1 0 0 1 7 21 H 4 A 1 1 0 0 1 3 20 V 17 A 1 1 0 0 1 4 16 Z M21 16h-3a2 2 0 0 0-2 2v3 M21 21v.01 M12 7v3a2 2 0 0 1-2 2H7 M3 12h.01 M12 3h.01 M12 16v.01 M16 12h1 M21 12v.01 M12 21v-1");
    public static readonly Geometry ChevronRight = Geometry.Parse("m9 18 6-6-6-6");
    public static readonly Geometry ArrowLeft = Geometry.Parse("m12 19-7-7 7-7 M19 12H5");
    public static readonly Geometry Monitor = Geometry.Parse("M 4 3 H 20 A 2 2 0 0 1 22 5 V 15 A 2 2 0 0 1 20 17 H 4 A 2 2 0 0 1 2 15 V 5 A 2 2 0 0 1 4 3 Z M 8 21 L 16 21 M 12 17 L 12 21");
    public static readonly Geometry Smartphone = Geometry.Parse("M 8 2 H 16 A 2 2 0 0 1 18 4 V 20 A 2 2 0 0 1 16 22 H 8 A 2 2 0 0 1 6 20 V 4 A 2 2 0 0 1 8 2 Z M12 18h.01");
    public static readonly Geometry SquareArrowOutUpRight = Geometry.Parse("M21 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h6 M21 3l-9 9 M15 3h6v6");
    public static readonly Geometry Clock = Geometry.Parse("M 2 12 A 10 10 0 1 0 22 12 A 10 10 0 1 0 2 12 Z M12 6v6l4 2");
    public static readonly Geometry Ellipsis = Geometry.Parse("M 11 12 A 1 1 0 1 0 13 12 A 1 1 0 1 0 11 12 Z M 18 12 A 1 1 0 1 0 20 12 A 1 1 0 1 0 18 12 Z M 4 12 A 1 1 0 1 0 6 12 A 1 1 0 1 0 4 12 Z");
    public static readonly Geometry TriangleAlert = Geometry.Parse("m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3 M12 9v4 M12 17h.01");
    public static readonly Geometry Info = Geometry.Parse("M 2 12 A 10 10 0 1 0 22 12 A 10 10 0 1 0 2 12 Z M12 16v-4 M12 8h.01");
    public static readonly Geometry Type = Geometry.Parse("M12 4v16 M4 7V5a1 1 0 0 1 1-1h14a1 1 0 0 1 1 1v2 M9 20h6");
    public static readonly Geometry CircleX = Geometry.Parse("M 2 12 A 10 10 0 1 0 22 12 A 10 10 0 1 0 2 12 Z M15 9l-6 6 M9 9l6 6");
    public static readonly Geometry CornerDownLeft = Geometry.Parse("M20 4v7a4 4 0 0 1-4 4H4 M9 10l-5 5 5 5");
    public static readonly Geometry LoaderCircle = Geometry.Parse("M21 12a9 9 0 1 1-6.219-8.56");
    public static readonly Geometry FileType = Geometry.Parse("M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z M14 2v5a1 1 0 0 0 1 1h5 M11 18h2 M12 12v6 M9 13v-.5a.5.5 0 0 1 .5-.5h5a.5.5 0 0 1 .5.5v.5");
    public static readonly Geometry Text = Geometry.Parse("M21 5H3 M15 12H3 M17 19H3");
    public static readonly Geometry LogIn = Geometry.Parse("m10 17 5-5-5-5 M15 12H3 M15 3h4a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2h-4");
}
