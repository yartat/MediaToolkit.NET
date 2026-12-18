#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Interop.Com;

/// <summary>
/// A COM object called through a <c>[GeneratedComInterface]</c> interface, released when the handle is disposed.
/// </summary>
/// <remarks>
/// <para>
/// The wrapper the generated marshaller makes for an interface-typed <c>out</c> parameter is a shared one, and
/// <see cref="ComObject.FinalRelease"/> does not let go of it: the object stays alive, and a file or a device it holds stays
/// open, until the garbage collector runs. A wrapper made with <see cref="CreateObjectFlags.UniqueInstance"/> is released at once,
/// so every interface that hands out an object declares the parameter as a raw <c>void**</c> and the caller adopts the
/// pointer here. Interface-typed <em>in</em> parameters are fine: they are only borrowed for the call.
/// </para>
/// <para>Copies of the handle share the one wrapper, so dispose only one of them.</para>
/// </remarks>
/// <typeparam name="T">The interface, which must be a generated COM interface.</typeparam>
[SupportedOSPlatform("windows")]
public readonly unsafe struct ComRef<T> : IDisposable
    where T : class
{
    private static readonly StrategyBasedComWrappers Wrappers = new();

    private ComRef(T value) => Value = value;

    /// <summary>The interface to call; null for a handle that holds nothing.</summary>
    public T Value { get; }

    /// <summary>True when the handle holds no object.</summary>
    public bool IsNull => Value is null;

    /// <summary>Takes over an owned interface pointer: the wrapper takes references of its own and the pointer's is given up.</summary>
    public static ComRef<T> Adopt(void* owned)
    {
        if (owned is null)
        {
            return default;
        }

        var handle = Borrow(owned);
        Com.Release(owned);
        return handle;
    }

    /// <summary>Wraps a pointer the caller keeps owning; the handle has references of its own.</summary>
    public static ComRef<T> Borrow(void* borrowed)
        => new((T)Wrappers.GetOrCreateObjectForComInstance((nint)borrowed, CreateObjectFlags.UniqueInstance));

    /// <summary>
    /// The raw interface pointer, for a native function that takes one. It is valid while this handle is, and carries no reference
    /// of its own: a function that keeps it must <c>AddRef</c> it.
    /// </summary>
    public void* Pointer
    {
        get
        {
            var pointer = ComInterfaceMarshaller<T>.ConvertToUnmanaged(Value);
            Com.Release(pointer);
            return pointer;
        }
    }

    /// <summary>Asks the object for another interface; the new handle is disposed separately.</summary>
    public ComRef<TOther> As<TOther>()
        where TOther : class
    {
        var iid = typeof(TOther).GUID;
        HResult.ThrowIfFailed(Com.QueryInterface(Pointer, iid, out var other), $"QueryInterface({iid:B})");
        return ComRef<TOther>.Adopt(other);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if ((object?)Value is ComObject comObject)
        {
            comObject.FinalRelease();
        }
    }
}
