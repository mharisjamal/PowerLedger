using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace PowerLedger.Sensors;

/// <summary>What WMI answered when it refused, as WBEMSTATUS names it: the statuses the code tells apart, and any other
/// as its number.</summary>
public enum WmiStatus
{
    /// <summary>WBEM_S_TIMEDOUT: a row or an answer didn't arrive in time.</summary>
    TimedOut = 0x40004,
    Failed = unchecked((int)0x80041001),
    NotFound = unchecked((int)0x80041002),
    AccessDenied = unchecked((int)0x80041003),
    ProviderFailure = unchecked((int)0x80041004),
    InvalidParameter = unchecked((int)0x80041008),
    NotSupported = unchecked((int)0x8004100C),
    InvalidNamespace = unchecked((int)0x8004100E),
    InvalidClass = unchecked((int)0x80041010),
    ProviderLoadFailure = unchecked((int)0x80041013),
    InvalidQuery = unchecked((int)0x80041017),
    InvalidMethod = unchecked((int)0x8004102E),
    ShuttingDown = unchecked((int)0x80041033),
    MethodNotImplemented = unchecked((int)0x80041055),
}

/// <summary>WMI refused a query or a call, with the status it gave.</summary>
internal sealed class WmiException : Exception
{
    public WmiException(WmiStatus status, string what)
        : base(FormattableString.Invariant($"WMI {what}: {Describe(status)} (0x{(uint)status:X8})"))
    {
        Status = status;
        HResult = (int)status;
    }

    public WmiStatus Status { get; }

    private static string Describe(WmiStatus status) => status switch
    {
        WmiStatus.TimedOut => "it took too long",
        WmiStatus.NotFound => "not found",
        WmiStatus.AccessDenied => "access denied",
        WmiStatus.ProviderFailure => "its provider failed",
        WmiStatus.InvalidParameter => "a parameter was wrong",
        WmiStatus.NotSupported => "not supported",
        WmiStatus.InvalidNamespace => "no such namespace",
        WmiStatus.InvalidClass => "no such class",
        WmiStatus.ProviderLoadFailure => "its provider didn't load",
        WmiStatus.InvalidQuery => "the query was wrong",
        WmiStatus.InvalidMethod or WmiStatus.MethodNotImplemented => "no such method",
        WmiStatus.ShuttingDown => "WMI is shutting down",
        _ => "it failed",
    };
}

/// <summary>
/// The one way this assembly asks WMI anything, through WMI's own COM interfaces, called by their vtables: the service is
/// compiled ahead of time (Plan AG), where neither System.Management nor .NET's built-in COM works. A value comes back as
/// System.Management gave it, by its CIM type: a uint32 as a uint, a uint16 array as a ushort[], a uint64 as a ulong, a
/// date as its text, an embedded object as a <see cref="WmiObject"/>. Queries are forward-only with a timeout, because a
/// hung WMI provider would otherwise stall whichever thread asked, and every row is disposed, because each one holds a COM
/// object. Each call runs in COM's multithreaded apartment, joined for the call and left after it.
/// </summary>
internal static class Wmi
{
    /// <summary>How long one row may take to arrive. Healthy queries answer in milliseconds.</summary>
    private static readonly TimeSpan RowTimeout = TimeSpan.FromSeconds(5);

    /// <summary>What WMI throws when it cannot answer: a refused or timed-out query, the WMI service stopping or
    /// restarting, or a namespace the caller may not read.</summary>
    public static bool IsFailure(Exception error) => error is WmiException or COMException or UnauthorizedAccessException;

    /// <summary>Whether WMI refusing a query with <paramref name="status"/> says only that its class has no instances, which
    /// is an answer: none. The provider behind the classes in root\wmi, the monitor classes among them, refuses with "Not
    /// supported" when no device provides an instance rather than list none, and a class that isn't registered at all,
    /// "Invalid class", has none either. Any other status, a timeout, access denied or a provider failure among them, is
    /// WMI failing to answer.</summary>
    public static bool MeansNoInstances(WmiStatus status) => status is WmiStatus.NotSupported or WmiStatus.InvalidClass;

    /// <summary>Runs one query and folds its rows. Throws whatever WMI throws; see <see cref="IsFailure"/>.</summary>
    public static T Read<T>(string scope, string query, Func<IReadOnlyList<WmiObject>, T> fold)
    {
        using var apartment = new ComApartment();
        using var connection = WmiConnection.Open(scope);
        var rows = new List<WmiObject>();
        try
        {
            connection.Query(query, rows, RowTimeout);
            return fold(rows);
        }
        finally
        {
            foreach (var row in rows) row.Dispose();
        }
    }

    /// <summary>As <see cref="Read{T}"/>, but a query WMI refuses because its class has no instances (see
    /// <see cref="MeansNoInstances"/>) folds no rows, for a class whose provider refuses rather than list none.</summary>
    public static T ReadInstances<T>(string scope, string query, Func<IReadOnlyList<WmiObject>, T> fold)
    {
        try
        {
            return Read(scope, query, fold);
        }
        catch (WmiException error) when (MeansNoInstances(error.Status))
        {
            return fold([]);
        }
    }

    /// <summary>As <see cref="Read{T}"/>, but a query WMI cannot answer comes back as <paramref name="fallback"/>.</summary>
    public static T ReadOr<T>(string scope, string query, Func<IReadOnlyList<WmiObject>, T> fold, T fallback)
        => Or(() => Read(scope, query, fold), fallback);

    /// <summary>As <see cref="ReadInstances{T}"/>, but a query WMI cannot answer comes back as null, for a caller that must
    /// tell no answer apart from an empty one.</summary>
    public static T? ReadOrNull<T>(string scope, string query, Func<IReadOnlyList<WmiObject>, T> fold) where T : class
        => Or<T?>(() => ReadInstances(scope, query, fold), null);

    /// <summary>
    /// Calls <paramref name="method"/> of the object at <paramref name="objectPath"/>, an instance's path or, for a static
    /// method, the name of its class <paramref name="className"/>, and folds what it gives back. Each input is a byte, a
    /// uint, a byte array or a string, which WMI takes for a uint8, a uint32, a uint8 array and a string. Waits at most
    /// <paramref name="timeout"/> for the answer. Throws whatever WMI throws; see <see cref="IsFailure"/>.
    /// </summary>
    public static T Invoke<T>(string scope, string className, string objectPath, string method,
        IReadOnlyList<(string Name, object Value)> inputs, TimeSpan timeout, Func<WmiObject, T> fold)
    {
        using var apartment = new ComApartment();
        using var connection = WmiConnection.Open(scope);
        using var output = connection.Invoke(className, objectPath, method, inputs, timeout);
        return fold(output);
    }

    /// <summary>What <paramref name="read"/> gives, or <paramref name="fallback"/> when WMI cannot answer.</summary>
    private static T Or<T>(Func<T> read, T fallback)
    {
        try
        {
            return read();
        }
        catch (Exception error) when (IsFailure(error))
        {
            return fallback;
        }
    }
}

/// <summary>The calling thread in COM's multithreaded apartment for as long as this lives: joined, or found in an apartment
/// already, which serves as well, and left again only when this joined it. Every COM object taken inside must be released
/// before it ends.</summary>
internal readonly struct ComApartment : IDisposable
{
    private const int MultiThreaded = 0;
    private readonly bool _joined;

    public ComApartment()
    {
        // S_OK and S_FALSE each want a CoUninitialize; RPC_E_CHANGED_MODE says the thread is in a single-threaded one.
        _joined = CoInitializeEx(IntPtr.Zero, MultiThreaded) >= 0;
    }

    public void Dispose()
    {
        if (_joined) CoUninitialize();
    }

    [DllImport("ole32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoInitializeEx(IntPtr reserved, int coInit);

    [DllImport("ole32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CoUninitialize();
}

/// <summary>One WMI object: a row a query gave, an embedded object, or what a method gave back, read property by property.
/// Holds a COM object until disposed.</summary>
internal sealed class WmiObject : IDisposable
{
    private IntPtr _object;

    /// <summary>Takes over a reference to an IWbemClassObject.</summary>
    internal WmiObject(IntPtr wbemClassObject) => _object = wbemClassObject;

    /// <summary>The property's value as System.Management gave it (see <see cref="Wmi"/>), or null when it has none. Throws a
    /// <see cref="WmiException"/> when the object has no such property.</summary>
    public object? this[string property] => Get(property);

    /// <summary>The IWbemClassObject, for a call that takes one.</summary>
    internal IntPtr Pointer => _object;

    public void Dispose()
    {
        var held = Interlocked.Exchange(ref _object, IntPtr.Zero);
        if (held != IntPtr.Zero) Wbem.Release(held);
    }

    /// <summary>Sets one input of a method call (see <see cref="Wmi.Invoke{T}"/>). Throws a <see cref="WmiException"/> when the
    /// method has no such input or the value doesn't suit it.</summary>
    internal unsafe void Put(string property, object input)
    {
        ObjectDisposedException.ThrowIf(_object == IntPtr.Zero, this);
        var value = WmiValues.To(input);
        try
        {
            fixed (char* name = property)
            {
                Wbem.Check(Wbem.Put(_object, name, &value), $"would not take {property}");
            }
        }
        finally
        {
            value.Dispose();
        }
    }

    private unsafe object? Get(string property)
    {
        ObjectDisposedException.ThrowIf(_object == IntPtr.Zero, this);
        var value = default(ComVariant);
        var cimType = 0;
        try
        {
            fixed (char* name = property)
            {
                Wbem.Check(Wbem.Get(_object, name, &value, &cimType), $"would not give {property}");
            }
            return WmiValues.From(&value, cimType);
        }
        finally
        {
            value.Dispose();
        }
    }
}

/// <summary>One connection to a WMI namespace on this machine, as IWbemServices, with the impersonation WMI's providers
/// need, as System.Management gave it.</summary>
internal sealed unsafe class WmiConnection : IDisposable
{
    /// <summary>WBEM_FLAG_RETURN_IMMEDIATELY and WBEM_FLAG_FORWARD_ONLY: rows as they come, never rewound.</summary>
    private const int ReturnImmediately = 0x10;
    private const int ForwardOnly = 0x20;

    /// <summary>WBEM_FLAG_CONNECT_USE_MAX_WAIT: a connection that doesn't come gives up after two minutes.</summary>
    private const int UseMaxWait = 0x80;

    /// <summary>WBEM_S_FALSE: the rows have ended.</summary>
    private const int NoMoreRows = 1;

    private const int InProcessServer = 1;

    private static readonly Guid LocatorClass = new("4590F811-1D3A-11D0-891F-00AA004B2E24");
    private static readonly Guid LocatorInterface = new("DC12A687-737F-11CF-884D-00AA004B2E24");

    private IntPtr _services;

    private WmiConnection(IntPtr services) => _services = services;

    /// <summary>Connects to a namespace, as <c>\\.\root\wmi</c> or <c>root\cimv2\power</c>.</summary>
    public static WmiConnection Open(string scope)
    {
        var locatorClass = LocatorClass;
        var locatorInterface = LocatorInterface;
        var locator = IntPtr.Zero;
        Wbem.Check(CoCreateInstance(&locatorClass, IntPtr.Zero, InProcessServer, &locatorInterface, &locator), "is not available");
        var path = Marshal.StringToBSTR(scope);
        var services = IntPtr.Zero;
        try
        {
            Wbem.Check(Wbem.ConnectServer(locator, path, UseMaxWait, &services), $"would not open {scope}");
            Wbem.Secure(services);
            var connection = new WmiConnection(services);
            services = IntPtr.Zero;
            return connection;
        }
        finally
        {
            if (services != IntPtr.Zero) Wbem.Release(services);
            Marshal.FreeBSTR(path);
            Wbem.Release(locator);
        }
    }

    /// <summary>Runs a WQL query, adding each row to <paramref name="rows"/> as it comes, so that the rows taken are the
    /// caller's to dispose whatever happens.</summary>
    public void Query(string query, List<WmiObject> rows, TimeSpan rowTimeout)
    {
        var language = Marshal.StringToBSTR("WQL");
        var text = Marshal.StringToBSTR(query);
        var enumerator = IntPtr.Zero;
        try
        {
            Wbem.Check(Wbem.ExecQuery(_services, language, text, ReturnImmediately | ForwardOnly, &enumerator), "would not run the query");
            Wbem.TrySecure(enumerator);
            var milliseconds = (int)rowTimeout.TotalMilliseconds;
            while (true)
            {
                var row = IntPtr.Zero;
                uint returned = 0;
                var status = Wbem.Next(enumerator, milliseconds, &row, &returned);
                if (status >= 0 && returned == 1)
                {
                    rows.Add(new WmiObject(row));
                    continue;
                }
                if (status == NoMoreRows) return;
                if (status == (int)WmiStatus.TimedOut) throw new WmiException(WmiStatus.TimedOut, "gave no row in time");
                Wbem.Check(status, "failed partway through the query");
                return;
            }
        }
        finally
        {
            if (enumerator != IntPtr.Zero) Wbem.Release(enumerator);
            Marshal.FreeBSTR(text);
            Marshal.FreeBSTR(language);
        }
    }

    /// <summary>Calls a method semisynchronously, so that it gives up after <paramref name="timeout"/>, and gives back what
    /// it returned (see <see cref="Wmi.Invoke{T}"/>).</summary>
    public WmiObject Invoke(string className, string objectPath, string method, IReadOnlyList<(string Name, object Value)> inputs, TimeSpan timeout)
    {
        var classPath = Marshal.StringToBSTR(className);
        var target = Marshal.StringToBSTR(objectPath);
        var methodName = Marshal.StringToBSTR(method);
        IntPtr type = IntPtr.Zero, signature = IntPtr.Zero, call = IntPtr.Zero;
        WmiObject? parameters = null;
        try
        {
            Wbem.Check(Wbem.GetObject(_services, classPath, &type), $"would not find {className}");
            fixed (char* name = method)
            {
                var described = Wbem.GetMethod(type, name, &signature);
                // A method the class lacks, as System.Management told it.
                if (described == (int)WmiStatus.NotFound) throw new WmiException(WmiStatus.MethodNotImplemented, $"has no {method}");
                Wbem.Check(described, $"would not describe {method}");
            }
            if (signature != IntPtr.Zero)
            {
                var instance = IntPtr.Zero;
                Wbem.Check(Wbem.SpawnInstance(signature, &instance), $"would not take the inputs of {method}");
                parameters = new WmiObject(instance);
                foreach (var (name, value) in inputs) parameters.Put(name, value);
            }
            else if (inputs.Count > 0)
            {
                throw new WmiException(WmiStatus.InvalidParameter, $"has no inputs for {method}");
            }
            Wbem.Check(Wbem.ExecMethod(_services, target, methodName, ReturnImmediately, parameters?.Pointer ?? IntPtr.Zero, &call), $"would not call {method}");
            Wbem.TrySecure(call);
            var output = IntPtr.Zero;
            var status = Wbem.GetResultObject(call, (int)timeout.TotalMilliseconds, &output);
            if (status == (int)WmiStatus.TimedOut) throw new WmiException(WmiStatus.TimedOut, $"gave no answer to {method} in time");
            Wbem.Check(status, $"failed to {method}");
            return new WmiObject(output);
        }
        finally
        {
            parameters?.Dispose();
            if (call != IntPtr.Zero) Wbem.Release(call);
            if (signature != IntPtr.Zero) Wbem.Release(signature);
            if (type != IntPtr.Zero) Wbem.Release(type);
            Marshal.FreeBSTR(methodName);
            Marshal.FreeBSTR(target);
            Marshal.FreeBSTR(classPath);
        }
    }

    public void Dispose()
    {
        var held = Interlocked.Exchange(ref _services, IntPtr.Zero);
        if (held != IntPtr.Zero) Wbem.Release(held);
    }

    [DllImport("ole32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoCreateInstance(Guid* classId, IntPtr outer, int context, Guid* interfaceId, IntPtr* instance);
}

/// <summary>WMI's COM methods, each called through its interface's vtable at the slot wbemcli.h declares it in, after
/// IUnknown's three.</summary>
internal static unsafe class Wbem
{
    /// <summary>RPC_C_AUTHN_WINNT, RPC_C_AUTHN_LEVEL_CALL and RPC_C_IMP_LEVEL_IMPERSONATE.</summary>
    private const int WindowsNt = 10;
    private const int AuthenticateCalls = 3;
    private const int Impersonate = 3;

    private static readonly Guid ClassObject = new("DC12A681-737F-11CF-884D-00AA004B2E24");

    /// <summary>Throws what <paramref name="status"/> says when it is a failure: a WMI status as a <see cref="WmiException"/>,
    /// any other as .NET's exception for it, as System.Management did.</summary>
    public static void Check(int status, string what)
    {
        if (status >= 0) return;
        if ((uint)status is >= 0x80041000 and <= 0x80045FFF) throw new WmiException((WmiStatus)status, what);
        throw Marshal.GetExceptionForHR(status) ?? new COMException($"WMI {what}", status);
    }

    /// <summary>Lets WMI act as the caller, which its providers need.</summary>
    public static void Secure(IntPtr proxy)
        => Check(CoSetProxyBlanket(proxy, WindowsNt, 0, IntPtr.Zero, AuthenticateCalls, Impersonate, IntPtr.Zero, 0), "would not act for the caller");

    /// <summary>As <see cref="Secure"/>, for an object that may be no proxy at all.</summary>
    public static void TrySecure(IntPtr proxy) => CoSetProxyBlanket(proxy, WindowsNt, 0, IntPtr.Zero, AuthenticateCalls, Impersonate, IntPtr.Zero, 0);

    public static void Release(IntPtr unknown) => ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(unknown, 2))(unknown);

    /// <summary>The IWbemClassObject behind an IUnknown WMI handed over, with a reference of its own.</summary>
    public static IntPtr AsClassObject(IntPtr unknown)
    {
        var id = ClassObject;
        var found = IntPtr.Zero;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(unknown, 0))(unknown, &id, &found), "gave an object that isn't one");
        return found;
    }

    /// <summary>IWbemLocator::ConnectServer, as the caller, with no locale and no context.</summary>
    public static int ConnectServer(IntPtr locator, IntPtr path, int flags, IntPtr* services)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, int, IntPtr, IntPtr, IntPtr*, int>)Slot(locator, 3))(
            locator, path, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, flags, IntPtr.Zero, IntPtr.Zero, services);

    /// <summary>IWbemServices::GetObject, synchronously.</summary>
    public static int GetObject(IntPtr services, IntPtr path, IntPtr* found)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr, IntPtr*, IntPtr*, int>)Slot(services, 6))(services, path, 0, IntPtr.Zero, found, null);

    /// <summary>IWbemServices::ExecQuery.</summary>
    public static int ExecQuery(IntPtr services, IntPtr language, IntPtr query, int flags, IntPtr* enumerator)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int, IntPtr, IntPtr*, int>)Slot(services, 20))(services, language, query, flags, IntPtr.Zero, enumerator);

    /// <summary>IWbemServices::ExecMethod, semisynchronously: the answer comes from the call result.</summary>
    public static int ExecMethod(IntPtr services, IntPtr path, IntPtr method, int flags, IntPtr inputs, IntPtr* call)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int, IntPtr, IntPtr, IntPtr*, IntPtr*, int>)Slot(services, 24))(
            services, path, method, flags, IntPtr.Zero, inputs, null, call);

    /// <summary>IEnumWbemClassObject::Next, one row at a time.</summary>
    public static int Next(IntPtr enumerator, int timeoutMilliseconds, IntPtr* row, uint* returned)
        => ((delegate* unmanaged[Stdcall]<IntPtr, int, uint, IntPtr*, uint*, int>)Slot(enumerator, 4))(enumerator, timeoutMilliseconds, 1, row, returned);

    /// <summary>IWbemClassObject::Get.</summary>
    public static int Get(IntPtr classObject, char* name, ComVariant* value, int* cimType)
        => ((delegate* unmanaged[Stdcall]<IntPtr, char*, int, ComVariant*, int*, int*, int>)Slot(classObject, 4))(classObject, name, 0, value, cimType, null);

    /// <summary>IWbemClassObject::Put, keeping the property's own type.</summary>
    public static int Put(IntPtr classObject, char* name, ComVariant* value)
        => ((delegate* unmanaged[Stdcall]<IntPtr, char*, int, ComVariant*, int, int>)Slot(classObject, 5))(classObject, name, 0, value, 0);

    /// <summary>IWbemClassObject::SpawnInstance.</summary>
    public static int SpawnInstance(IntPtr classObject, IntPtr* instance)
        => ((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)Slot(classObject, 15))(classObject, 0, instance);

    /// <summary>IWbemClassObject::GetMethod, for the inputs' signature alone.</summary>
    public static int GetMethod(IntPtr classObject, char* name, IntPtr* inputs)
        => ((delegate* unmanaged[Stdcall]<IntPtr, char*, int, IntPtr*, IntPtr*, int>)Slot(classObject, 19))(classObject, name, 0, inputs, null);

    /// <summary>IWbemCallResult::GetResultObject.</summary>
    public static int GetResultObject(IntPtr call, int timeoutMilliseconds, IntPtr* result)
        => ((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)Slot(call, 3))(call, timeoutMilliseconds, result);

    private static IntPtr Slot(IntPtr instance, int slot) => (*(IntPtr**)instance)[slot];

    [DllImport("ole32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoSetProxyBlanket(IntPtr proxy, int authenticationService, int authorizationService, IntPtr principal,
        int authenticationLevel, int impersonationLevel, IntPtr identity, int capabilities);
}

/// <summary>Between WMI's VARIANTs and .NET's values, by CIM type, as System.Management converts them.</summary>
internal static unsafe class WmiValues
{
    /// <summary>CIMTYPE: the type of a value, with <see cref="ArrayFlag"/> for an array of it.</summary>
    internal const int SInt16 = 2, SInt32 = 3, Real32 = 4, Real64 = 5, String = 8, Boolean = 11, Object = 13, SInt8 = 16, UInt8 = 17,
        UInt16 = 18, UInt32 = 19, SInt64 = 20, UInt64 = 21, DateTime = 101, Reference = 102, Char16 = 103, ArrayFlag = 0x2000;

    /// <summary>The value a VARIANT holds for a property of <paramref name="cimType"/>, or null when it holds none. An object
    /// it holds is taken with a reference of its own, so the VARIANT can be cleared afterwards.</summary>
    public static object? From(ComVariant* value, int cimType)
    {
        var type = value->VarType;
        if (type is VarEnum.VT_EMPTY or VarEnum.VT_NULL) return null;
        var data = (byte*)Unsafe.AsPointer(ref value->GetRawDataRef<byte>());
        return (type & VarEnum.VT_ARRAY) != 0 ? Array(*(IntPtr*)data, cimType & ~ArrayFlag) : Scalar(type, data, cimType & ~ArrayFlag);
    }

    /// <summary>A VARIANT for one input of a method call: a byte, a uint, a byte array or a string, as WMI takes a uint8, a
    /// uint32, a uint8 array and a string.</summary>
    public static ComVariant To(object input)
    {
        switch (input)
        {
            case byte number:
                return ComVariant.CreateRaw(VarEnum.VT_UI1, number);
            case uint number:
                // WMI holds a uint32 in a VT_I4.
                return ComVariant.CreateRaw(VarEnum.VT_I4, unchecked((int)number));
            case string text:
                return ComVariant.Create(text);
            case byte[] bytes:
                var array = SafeArrayCreateVector((ushort)VarEnum.VT_UI1, 0, (uint)bytes.Length);
                if (array == IntPtr.Zero) throw new OutOfMemoryException("Windows would not make an array for WMI.");
                if (bytes.Length > 0)
                {
                    var status = SafeArrayAccessData(array, out var data);
                    if (status < 0)
                    {
                        SafeArrayDestroy(array);
                        Wbem.Check(status, "would not fill an array");
                    }
                    Marshal.Copy(bytes, 0, data, bytes.Length);
                    SafeArrayUnaccessData(array);
                }
                return ComVariant.CreateRaw(VarEnum.VT_ARRAY | VarEnum.VT_UI1, array);
            default:
                throw new ArgumentException($"WMI takes no {input.GetType().Name} here.", nameof(input));
        }
    }

    /// <summary>One value of <paramref name="cimType"/>, held as <paramref name="type"/> at <paramref name="data"/>.</summary>
    private static object? Scalar(VarEnum type, byte* data, int cimType)
    {
        switch (type)
        {
            case VarEnum.VT_BSTR:
                // A null BSTR is no text at all, as .NET's own VARIANT marshalling gave it.
                if (*(IntPtr*)data == IntPtr.Zero) return null;
                var text = Marshal.PtrToStringBSTR(*(IntPtr*)data);
                return cimType switch
                {
                    SInt64 => long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture),
                    UInt64 => ulong.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture),
                    _ => text,
                };
            case VarEnum.VT_UNKNOWN or VarEnum.VT_DISPATCH:
                var unknown = *(IntPtr*)data;
                return unknown == IntPtr.Zero ? null : new WmiObject(Wbem.AsClassObject(unknown));
            case VarEnum.VT_R4 when cimType is Real32 or Real64:
                return cimType == Real32 ? *(float*)data : (double)*(float*)data;
            case VarEnum.VT_R8 when cimType is Real32 or Real64:
                return cimType == Real64 ? *(double*)data : (float)*(double*)data;
        }

        long number = type switch
        {
            VarEnum.VT_I1 => *(sbyte*)data,
            VarEnum.VT_UI1 => *data,
            VarEnum.VT_I2 or VarEnum.VT_BOOL => *(short*)data,
            VarEnum.VT_UI2 => *(ushort*)data,
            VarEnum.VT_I4 or VarEnum.VT_INT => *(int*)data,
            VarEnum.VT_UI4 or VarEnum.VT_UINT => *(uint*)data,
            VarEnum.VT_I8 => *(long*)data,
            VarEnum.VT_UI8 => unchecked((long)*(ulong*)data),
            _ => throw new WmiException(WmiStatus.Failed, FormattableString.Invariant($"gave a value of a kind it doesn't read ({type})")),
        };
        return cimType switch
        {
            Boolean => number != 0,
            SInt8 => unchecked((sbyte)number),
            UInt8 => unchecked((byte)number),
            SInt16 => unchecked((short)number),
            UInt16 => unchecked((ushort)number),
            SInt32 => unchecked((int)number),
            UInt32 => unchecked((uint)number),
            SInt64 => number,
            UInt64 => unchecked((ulong)number),
            Real32 => (float)number,
            Real64 => (double)number,
            Char16 => unchecked((char)number),
            _ => unchecked((int)number),
        };
    }

    /// <summary>An array of <paramref name="cimType"/> from a SAFEARRAY, typed as System.Management typed it: a ushort[]
    /// for uint16, a string[] for strings, a <see cref="WmiObject"/>[] for embedded objects, and so on.</summary>
    private static object? Array(IntPtr array, int cimType)
    {
        if (array == IntPtr.Zero) return null;
        Wbem.Check(SafeArrayGetVartype(array, out var elementType), "gave an array of an unknown kind");
        Wbem.Check(SafeArrayGetLBound(array, 1, out var lower), "gave an array without bounds");
        Wbem.Check(SafeArrayGetUBound(array, 1, out var upper), "gave an array without bounds");
        var count = Math.Max(0, upper - lower + 1);
        var size = (int)SafeArrayGetElemsize(array);
        Wbem.Check(SafeArrayAccessData(array, out var data), "would not open an array");
        var values = new object?[count];
        try
        {
            for (var index = 0; index < count; index++) values[index] = Scalar((VarEnum)elementType, (byte*)data + index * size, cimType);
        }
        catch
        {
            foreach (var value in values) (value as WmiObject)?.Dispose();
            throw;
        }
        finally
        {
            SafeArrayUnaccessData(array);
        }
        return cimType switch
        {
            SInt8 => Typed<sbyte>(values),
            UInt8 => Typed<byte>(values),
            SInt16 => Typed<short>(values),
            UInt16 => Typed<ushort>(values),
            SInt32 => Typed<int>(values),
            UInt32 => Typed<uint>(values),
            SInt64 => Typed<long>(values),
            UInt64 => Typed<ulong>(values),
            Real32 => Typed<float>(values),
            Real64 => Typed<double>(values),
            Boolean => Typed<bool>(values),
            Char16 => Typed<char>(values),
            String or DateTime or Reference => Typed<string>(values),
            Object => Typed<WmiObject>(values),
            _ => values,
        };
    }

    private static T[] Typed<T>(object?[] values)
    {
        var typed = new T[values.Length];
        for (var index = 0; index < values.Length; index++) typed[index] = (T)values[index]!;
        return typed;
    }

    [DllImport("oleaut32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SafeArrayGetVartype(IntPtr array, out ushort type);

    [DllImport("oleaut32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SafeArrayGetLBound(IntPtr array, uint dimension, out int bound);

    [DllImport("oleaut32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SafeArrayGetUBound(IntPtr array, uint dimension, out int bound);

    [DllImport("oleaut32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint SafeArrayGetElemsize(IntPtr array);

    [DllImport("oleaut32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SafeArrayAccessData(IntPtr array, out IntPtr data);

    [DllImport("oleaut32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SafeArrayUnaccessData(IntPtr array);

    [DllImport("oleaut32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SafeArrayCreateVector(ushort type, int lowerBound, uint count);

    [DllImport("oleaut32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SafeArrayDestroy(IntPtr array);
}
