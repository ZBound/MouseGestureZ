using System.Runtime.InteropServices;

namespace MouseGestureZ.Native;

/// <summary>
/// Leading part of the MSAA IAccessible vtable, up to get_accRole. Early-bound on purpose: going through
/// <c>dynamic</c> pulled Microsoft.CSharp and the expression compiler into the daemon and JIT-compiled them inside
/// the first right-click on a file list.
/// </summary>
[ComImport]
[Guid("618736e0-3c3d-11cf-810c-00aa00389b71")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IAccessible
{
    [PreserveSig] int get_accParent([MarshalAs(UnmanagedType.IDispatch)] out object? parent);
    [PreserveSig] int get_accChildCount(out int count);
    [PreserveSig] int get_accChild([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.IDispatch)] out object? result);
    [PreserveSig] int get_accName([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string? name);
    [PreserveSig] int get_accValue([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string? value);
    [PreserveSig] int get_accDescription([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string? description);
    [PreserveSig] int get_accRole([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.Struct)] out object? role);
}
