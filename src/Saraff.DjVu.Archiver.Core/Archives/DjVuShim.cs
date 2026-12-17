using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Saraff.DjVu;
using Saraff.DjVu.Native;

namespace Saraff.DjVu.Archiver.Archives;

internal static class DjVuShim {

    private const int SupportedAbiVersion = 1;
    private const string LibraryName = "saraff_djvu_shim";

    public static bool IsAvailable {
        get {
            try {
                if (!NativeLibraryLoader.IsShimAvailable) {
                    return false;
                }
                return AbiVersion() == SupportedAbiVersion;
            } catch (Exception exception) when (
                exception is DllNotFoundException
                || exception is EntryPointNotFoundException
                || exception is BadImageFormatException) {
                return false;
            }
        }
    }

    public static bool TryEncodeDirm(
        IReadOnlyList<int> pageSizes,
        out byte[] dirmData,
        out string? error) {

        return TryEncodeDirm(pageSizes, bundled: true, prefix: null, out dirmData, out error);
    }

    public static bool TryEncodeDirm(
        IReadOnlyList<int> pageSizes,
        bool bundled,
        string? prefix,
        out byte[] dirmData,
        out string? error) {

        dirmData = Array.Empty<byte>();
        error = null;
        if (pageSizes == null || pageSizes.Count == 0) {
            error = "The document has no pages.";
            return false;
        }
        var sizes = new int[pageSizes.Count];
        for (int i = 0; i < sizes.Length; i++) {
            int size = pageSizes[i];
            if (size < 0 || size > 0xFFFFFF) {
                error = "The page size cannot be stored in a DjVu directory: " + size;
                return false;
            }
            sizes[i] = size;
        }
        IntPtr prefixPointer = IntPtr.Zero;
        NativeBuffer buffer = default;
        try {
            if (!string.IsNullOrEmpty(prefix)) {
                prefixPointer = Marshal.StringToCoTaskMemUTF8(prefix!);
            }
            int result = EncodeDirm(
                sizes,
                sizes.Length,
                bundled ? 1 : 0,
                prefixPointer,
                out buffer);
            if (result != 0) {
                error = GetLastError();
                return false;
            }
            dirmData = CopyBuffer(ref buffer);
            return dirmData.Length >= 3;
        } catch (Exception exception) when (
            exception is DllNotFoundException
            || exception is EntryPointNotFoundException
            || exception is BadImageFormatException) {
            error = exception.Message;
            return false;
        } finally {
            if (prefixPointer != IntPtr.Zero) {
                Marshal.FreeCoTaskMem(prefixPointer);
            }
            FreeBuffer(ref buffer);
        }
    }

    public static bool TryEncodeIndirectDirmShared(
        IReadOnlyList<int> pageSizes,
        int sharedSize,
        string sharedName,
        out byte[] dirmData,
        out string? error) {

        dirmData = Array.Empty<byte>();
        error = null;
        if (pageSizes == null || pageSizes.Count == 0) {
            error = "The document has no pages.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(sharedName)) {
            error = "A shared component name is required.";
            return false;
        }
        if (sharedSize < 0 || sharedSize > 0xFFFFFF) {
            error = "The shared component size cannot be stored in a DjVu directory: " + sharedSize;
            return false;
        }
        var sizes = new int[pageSizes.Count];
        for (int i = 0; i < sizes.Length; i++) {
            int size = pageSizes[i];
            if (size < 0 || size > 0xFFFFFF) {
                error = "The page size cannot be stored in a DjVu directory: " + size;
                return false;
            }
            sizes[i] = size;
        }
        IntPtr namePointer = IntPtr.Zero;
        NativeBuffer buffer = default;
        try {
            namePointer = Marshal.StringToCoTaskMemUTF8(sharedName);
            int result = EncodeDirmShared(
                sizes,
                sizes.Length,
                sharedSize,
                namePointer,
                out buffer);
            if (result != 0) {
                error = GetLastError();
                return false;
            }
            byte[] raw = CopyBuffer(ref buffer);
            if (raw.Length < 3) {
                error = "The native directory encoder returned an empty directory.";
                return false;
            }
            int count = (raw[1] << 8) | raw[2];
            int offsetTableLength = 4 * count;
            if ((raw[0] & 0x80) != 0) {
                if (raw.Length < 3 + offsetTableLength) {
                    error = "The native directory encoder returned a truncated bundled directory.";
                    return false;
                }
                var indirect = new byte[3 + raw.Length - 3 - offsetTableLength];
                indirect[0] = (byte)(raw[0] & 0x7F);
                indirect[1] = raw[1];
                indirect[2] = raw[2];
                Buffer.BlockCopy(raw, 3 + offsetTableLength, indirect, 3, raw.Length - 3 - offsetTableLength);
                dirmData = indirect;
            } else {
                dirmData = raw;
            }
            if (!TryReadDirmHeader(dirmData, out bool bundled, out int decodedCount)
                || bundled
                || decodedCount != count) {
                error = "The native directory encoder returned an invalid indirect directory.";
                dirmData = Array.Empty<byte>();
                return false;
            }
            return true;
        } catch (Exception exception) when (
            exception is DllNotFoundException
            || exception is EntryPointNotFoundException
            || exception is BadImageFormatException) {
            error = exception.Message;
            return false;
        } finally {
            if (namePointer != IntPtr.Zero) {
                Marshal.FreeCoTaskMem(namePointer);
            }
            FreeBuffer(ref buffer);
        }
    }

    public static bool TryDecodeDirm(
        byte[] dirmData,
        out IReadOnlyList<DjVuDirmEntry> entries,
        out string? error) {

        entries = Array.Empty<DjVuDirmEntry>();
        error = null;
        if (dirmData == null || dirmData.Length < 3) {
            error = "The directory chunk is truncated.";
            return false;
        }
        GCHandle handle = default;
        NativeBuffer buffer = default;
        try {
            handle = GCHandle.Alloc(dirmData, GCHandleType.Pinned);
            int result = DecodeDirmFiles(
                handle.AddrOfPinnedObject(),
                (UIntPtr)(uint)dirmData.Length,
                out buffer);
            if (result != 0) {
                error = GetLastError();
                return false;
            }
            byte[] raw = CopyBuffer(ref buffer);
            return TryParseDirmEntries(raw, out entries, out error);
        } catch (Exception exception) when (
            exception is DllNotFoundException
            || exception is EntryPointNotFoundException
            || exception is BadImageFormatException) {
            error = exception.Message;
            return false;
        } finally {
            FreeBuffer(ref buffer);
            if (handle.IsAllocated) {
                handle.Free();
            }
        }
    }

    public static bool TryUpdateDirmSize(
        byte[] dirmData,
        bool bundled,
        string name,
        int newSize,
        out byte[] updated,
        out string? error) {

        updated = Array.Empty<byte>();
        error = null;
        if (dirmData == null || dirmData.Length < 3) {
            error = "The directory chunk is truncated.";
            return false;
        }
        if (string.IsNullOrEmpty(name)) {
            error = "A component file name is required.";
            return false;
        }
        if (newSize < 0 || newSize > 0xFFFFFF) {
            error = "The component size cannot be stored in a DjVu directory: " + newSize;
            return false;
        }
        GCHandle dataHandle = default;
        IntPtr namePointer = IntPtr.Zero;
        NativeBuffer buffer = default;
        try {
            dataHandle = GCHandle.Alloc(dirmData, GCHandleType.Pinned);
            namePointer = Marshal.StringToCoTaskMemUTF8(name);
            int result = UpdateDirmSize(
                dataHandle.AddrOfPinnedObject(),
                (UIntPtr)(uint)dirmData.Length,
                bundled ? 1 : 0,
                namePointer,
                newSize,
                out buffer);
            if (result != 0) {
                error = GetLastError();
                return false;
            }
            updated = CopyBuffer(ref buffer);
            return updated.Length >= 3;
        } catch (Exception exception) when (
            exception is DllNotFoundException
            || exception is EntryPointNotFoundException
            || exception is BadImageFormatException) {
            error = exception.Message;
            return false;
        } finally {
            if (namePointer != IntPtr.Zero) {
                Marshal.FreeCoTaskMem(namePointer);
            }
            if (dataHandle.IsAllocated) {
                dataHandle.Free();
            }
            FreeBuffer(ref buffer);
        }
    }

    public static bool TryReadDirmHeader(
        byte[] dirmData,
        out bool bundled,
        out int pageCount) {

        bundled = false;
        pageCount = 0;
        if (dirmData == null || dirmData.Length < 3) {
            return false;
        }
        bundled = (dirmData[0] & 0x80) != 0;
        int version = dirmData[0] & 0x7F;
        if (version != 1) {
            return false;
        }
        pageCount = (dirmData[1] << 8) | dirmData[2];
        return pageCount > 0;
    }

    private static bool TryParseDirmEntries(
        byte[] raw,
        out IReadOnlyList<DjVuDirmEntry> entries,
        out string? error) {

        entries = Array.Empty<DjVuDirmEntry>();
        error = null;
        if (raw.Length < 4) {
            error = "The decoded directory is truncated.";
            return false;
        }
        int count = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(0, 4));
        if (count < 0 || count > 1000000) {
            error = "The decoded directory has an invalid entry count.";
            return false;
        }
        var result = new List<DjVuDirmEntry>(count);
        int position = 4;
        for (int i = 0; i < count; i++) {
            if (position < 0 || position > raw.Length - 4) {
                error = "The decoded directory is truncated.";
                return false;
            }
            int nameLength = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(position, 4));
            position += 4;
            if (nameLength < 0 || (long)position + nameLength + 8 > raw.Length) {
                error = "The decoded directory entry is truncated.";
                return false;
            }
            string name = Encoding.UTF8.GetString(raw, position, nameLength);
            position += nameLength;
            int type = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(position, 4));
            int size = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(position + 4, 4));
            position += 8;
            result.Add(new DjVuDirmEntry(name, type, size));
        }
        entries = result;
        return true;
    }

    public static bool TryEncodeOutline(
        IReadOnlyList<DjVuBookmark> bookmarks,
        out byte[] navmData,
        out string? error) {

        navmData = Array.Empty<byte>();
        error = null;
        byte[] binary = SerializeBookmarks(bookmarks);
        GCHandle handle = default;
        NativeBuffer buffer = default;
        try {
            handle = GCHandle.Alloc(binary, GCHandleType.Pinned);
            int result = EncodeOutline(
                handle.AddrOfPinnedObject(),
                (UIntPtr)(uint)binary.Length,
                out buffer);
            if (result != 0) {
                error = GetLastError();
                return false;
            }
            navmData = CopyBuffer(ref buffer);
            return true;
        } catch (Exception exception) when (
            exception is DllNotFoundException
            || exception is EntryPointNotFoundException
            || exception is BadImageFormatException) {
            error = exception.Message;
            return false;
        } finally {
            FreeBuffer(ref buffer);
            if (handle.IsAllocated) {
                handle.Free();
            }
        }
    }

    private static byte[] SerializeBookmarks(IReadOnlyList<DjVuBookmark>? bookmarks) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        WriteBookmarkList(writer, bookmarks);
        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteBookmarkList(
        BinaryWriter writer,
        IReadOnlyList<DjVuBookmark>? bookmarks) {

        int count = bookmarks?.Count ?? 0;
        writer.Write(count);
        if (bookmarks == null) {
            return;
        }
        foreach (DjVuBookmark bookmark in bookmarks) {
            WriteString(writer, bookmark.Title ?? "");
            WriteString(writer, bookmark.Target ?? "");
            WriteBookmarkList(writer, bookmark.Children);
        }
    }

    private static void WriteString(BinaryWriter writer, string value) {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static byte[] CopyBuffer(ref NativeBuffer buffer) {
        if (buffer.Data == IntPtr.Zero || buffer.Size == UIntPtr.Zero) {
            return Array.Empty<byte>();
        }
        int length = checked((int)buffer.Size);
        var result = new byte[length];
        Marshal.Copy(buffer.Data, result, 0, length);
        return result;
    }

    private static void FreeBuffer(ref NativeBuffer buffer) {
        if (buffer.Data == IntPtr.Zero) {
            return;
        }
        try {
            BufferFree(ref buffer);
        } catch (Exception exception) when (
            exception is DllNotFoundException
            || exception is EntryPointNotFoundException
            || exception is BadImageFormatException) {
        }
        buffer = default;
    }

    private static string? GetLastError() {
        try {
            IntPtr pointer = LastError();
            return pointer == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(pointer);
        } catch (Exception exception) when (
            exception is DllNotFoundException
            || exception is EntryPointNotFoundException
            || exception is BadImageFormatException) {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBuffer {
        public IntPtr Data;
        public UIntPtr Size;
    }

    [DllImport(LibraryName, EntryPoint = "saraff_djvu_abi_version", CallingConvention = CallingConvention.Cdecl)]
    private static extern int AbiVersion();

    [DllImport(LibraryName, EntryPoint = "saraff_djvu_last_error", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr LastError();

    [DllImport(LibraryName, EntryPoint = "saraff_djvu_encode_dirm", CallingConvention = CallingConvention.Cdecl)]
    private static extern int EncodeDirm(
        int[] sizes,
        int count,
        int bundled,
        IntPtr prefix,
        out NativeBuffer buffer);

    [DllImport(LibraryName, EntryPoint = "saraff_djvu_encode_dirm_shared", CallingConvention = CallingConvention.Cdecl)]
    private static extern int EncodeDirmShared(
        int[] pageSizes,
        int pageCount,
        int sharedSize,
        IntPtr sharedName,
        out NativeBuffer buffer);

    [DllImport(LibraryName, EntryPoint = "saraff_djvu_encode_outline", CallingConvention = CallingConvention.Cdecl)]
    private static extern int EncodeOutline(
        IntPtr data,
        UIntPtr size,
        out NativeBuffer buffer);

    [DllImport(LibraryName, EntryPoint = "saraff_djvu_decode_dirm_files", CallingConvention = CallingConvention.Cdecl)]
    private static extern int DecodeDirmFiles(
        IntPtr data,
        UIntPtr size,
        out NativeBuffer buffer);

    [DllImport(LibraryName, EntryPoint = "saraff_djvu_update_dirm_size", CallingConvention = CallingConvention.Cdecl)]
    private static extern int UpdateDirmSize(
        IntPtr data,
        UIntPtr size,
        int bundled,
        IntPtr name,
        int newSize,
        out NativeBuffer buffer);

    [DllImport(LibraryName, EntryPoint = "saraff_djvu_buffer_free", CallingConvention = CallingConvention.Cdecl)]
    private static extern void BufferFree(ref NativeBuffer buffer);
}

internal sealed record DjVuDirmEntry(string Name, int Type, int Size);
