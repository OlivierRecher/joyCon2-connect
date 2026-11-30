using System.Runtime.InteropServices;

namespace JoyCon2Connect.Linux.Native;

/// <summary>The handful of libc calls the app needs: raw fds for uinput and for the GATT
/// sockets BlueZ hands over (AcquireNotify / AcquireWrite).</summary>
internal static unsafe partial class Libc
{
    public const int O_RDWR = 0x0002, O_WRONLY = 0x0001, O_NONBLOCK = 0x0800, O_CLOEXEC = 0x80000;
    public const short POLLIN = 0x001, POLLOUT = 0x004, POLLERR = 0x008, POLLHUP = 0x010, POLLNVAL = 0x020;
    public const int EINTR = 4, EAGAIN = 11, ENOENT = 2, EACCES = 13, EPERM = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int Open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    public static partial int Close(int fd);

    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    public static partial nint Read(int fd, byte* buffer, nint count);

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    public static partial nint Write(int fd, byte* buffer, nint count);

    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    public static partial int Poll(PollFd* fds, nuint count, int timeoutMs);

    /// <summary>ioctl is variadic in C; passing the argument as a pointer-sized value is what
    /// glibc and musl expect on x86-64 and arm64.</summary>
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(int fd, nuint request, nint argument);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(int fd, nuint request, void* argument);

    [LibraryImport("libc", EntryPoint = "getuid")]
    public static partial uint GetUid();

    public static int LastError => Marshal.GetLastPInvokeError();

    public static string ErrorText(int errno) => Marshal.GetPInvokeErrorMessage(errno);

    /// <summary>Writes one datagram (or one uinput batch), retrying on EINTR. False on any other error.</summary>
    public static bool WriteAll(int fd, ReadOnlySpan<byte> data) => TryWrite(fd, data, out _);

    /// <summary>Like <see cref="WriteAll"/> but reports errno (EAGAIN when a non-blocking socket is full).</summary>
    public static bool TryWrite(int fd, ReadOnlySpan<byte> data, out int errno)
    {
        fixed (byte* p = data)
        {
            while (true)
            {
                nint n = Write(fd, p, data.Length);
                if (n == data.Length) { errno = 0; return true; }
                errno = n < 0 ? LastError : EAGAIN;
                if (n < 0 && errno == EINTR) continue;
                return false;
            }
        }
    }

    /// <summary>Waits for data. Returns the byte count, 0 on timeout, -1 when the fd is closed or broken.</summary>
    public static int ReadWithTimeout(int fd, Span<byte> buffer, int timeoutMs)
    {
        var pfd = new PollFd { Fd = fd, Events = POLLIN };
        int r = Poll(&pfd, 1, timeoutMs);
        if (r == 0) return 0;
        if (r < 0) return LastError == EINTR ? 0 : -1;
        if ((pfd.Revents & POLLIN) == 0 && (pfd.Revents & (POLLHUP | POLLERR | POLLNVAL)) != 0) return -1;
        fixed (byte* p = buffer)
        {
            nint n = Read(fd, p, buffer.Length);
            if (n > 0) return (int)n;
            if (n < 0 && LastError is EINTR or EAGAIN) return 0;
            return -1;
        }
    }
}
