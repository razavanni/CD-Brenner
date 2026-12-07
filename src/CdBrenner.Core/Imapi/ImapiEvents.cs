using System.Runtime.InteropServices;

namespace CdBrenner.Core.Imapi;

/// <summary>
/// Fortschritts-Ereignisse der Windows-Brennschnittstelle IMAPI2.
/// Die Ereignisse sind COM-Dispinterfaces; <see cref="ComEventsHelper"/> verbindet sie mit Delegates.
/// </summary>
internal static class ImapiEvents
{
    public static readonly Guid DataEvents = new("2735413C-7F64-5B0F-8F00-5D77AFBE261E");
    public static readonly Guid TrackAtOnceEvents = new("2735413F-7F64-5B0F-8F00-5D77AFBE261E");
    public static readonly Guid EraseEvents = new("2735413A-7F64-5B0F-8F00-5D77AFBE261E");
    public static readonly Guid FileSystemImageEvents = new("2C941FDF-975B-59BE-A960-9A2A262853A5");

    public const int DispIdFormatUpdate = 0x200;
    public const int DispIdFileSystemUpdate = 0x100;

    public delegate void FormatUpdate(object sender, object args);
    public delegate void EraseUpdate(object sender, int elapsedSeconds, int estimatedTotalSeconds);
    public delegate void FileSystemUpdate(object sender, string currentFile, int copiedSectors, int totalSectors);

    /// <summary>Hängt einen Handler an und gibt ein Objekt zurück, das ihn beim Dispose wieder entfernt.</summary>
    public static IDisposable Subscribe(object comObject, Guid iid, int dispId, Delegate handler)
    {
        ComEventsHelper.Combine(comObject, iid, dispId, handler);
        return new Subscription(comObject, iid, dispId, handler);
    }

    private sealed class Subscription(object com, Guid iid, int dispId, Delegate handler) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { ComEventsHelper.Remove(com, iid, dispId, handler); } catch { /* Objekt bereits freigegeben */ }
        }
    }
}
