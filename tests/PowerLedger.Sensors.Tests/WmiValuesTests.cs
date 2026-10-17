using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using PowerLedger.Sensors;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>
/// The service's WMI client turns WMI's VARIANTs into .NET values by CIM type, as System.Management did (Plan AG): WMI
/// holds a uint16 and a uint32 in a VT_I4 and a uint64 as text, and System.Management gave them back as a ushort, a uint
/// and a ulong. Built here from VARIANTs made by hand, so no WMI is needed; WmiHardwareTests holds the client to
/// System.Management on real classes.
/// </summary>
public unsafe class WmiValuesTests
{
    public static TheoryData<int, object> Scalars => new()
    {
        { WmiValues.UInt32, 4294967295u },
        { WmiValues.UInt16, (ushort)65535 },
        { WmiValues.UInt8, (byte)200 },
        { WmiValues.SInt32, -5 },
        { WmiValues.SInt16, (short)-300 },
        { WmiValues.Boolean, true },
        { WmiValues.String, "DISPLAY\\DELA0B1\\5&2F5A1B&0&UID4353_0" },
        { WmiValues.DateTime, "20260917101500.000000+000" },
        { WmiValues.UInt64, 18446744073709551615ul },
        { WmiValues.SInt64, -9223372036854775807L },
        { WmiValues.Real64, 2.5 },
        { WmiValues.Char16, 'W' },
    };

    [Theory]
    [MemberData(nameof(Scalars))]
    public void A_value_comes_back_as_the_dotnet_type_of_its_cim_type(int cimType, object expected)
    {
        var value = AsWmiHoldsIt(cimType, expected);
        try
        {
            var read = WmiValues.From(&value, cimType);
            read.ShouldBe(expected);
            read!.GetType().ShouldBe(expected.GetType());
        }
        finally
        {
            value.Dispose();
        }
    }

    [Theory]
    [InlineData(WmiValues.UInt32)]
    [InlineData(WmiValues.String)]
    [InlineData(WmiValues.UInt16 | WmiValues.ArrayFlag)]
    public void A_property_with_no_value_comes_back_as_null(int cimType)
    {
        var value = ComVariant.Null;
        WmiValues.From(&value, cimType).ShouldBeNull();
        var empty = default(ComVariant);
        WmiValues.From(&empty, cimType).ShouldBeNull();
    }

    [Fact]
    public void A_uint16_array_held_in_a_vt_i4_array_comes_back_as_a_ushort_array()
    {
        // WmiMonitorID's ManufacturerName, "DEL" and its zero padding.
        var value = Array(VarEnum.VT_I4, [68, 69, 76, 0]);
        try
        {
            WmiValues.From(&value, WmiValues.UInt16 | WmiValues.ArrayFlag).ShouldBe(new ushort[] { 68, 69, 76, 0 });
        }
        finally
        {
            value.Dispose();
        }
    }

    [Fact]
    public void Arrays_of_bytes_and_of_text_come_back_as_byte_and_string_arrays()
    {
        var bytes = WmiValues.To(new byte[] { 0xDC, 1, 0, 0 });
        var empty = WmiValues.To(System.Array.Empty<byte>());
        var text = ArrayOfText("BIOS 1.2", "INSYDE");
        try
        {
            bytes.VarType.ShouldBe(VarEnum.VT_ARRAY | VarEnum.VT_UI1);
            WmiValues.From(&bytes, WmiValues.UInt8 | WmiValues.ArrayFlag).ShouldBe(new byte[] { 0xDC, 1, 0, 0 });
            WmiValues.From(&empty, WmiValues.UInt8 | WmiValues.ArrayFlag).ShouldBe(System.Array.Empty<byte>());
            WmiValues.From(&text, WmiValues.String | WmiValues.ArrayFlag).ShouldBe(new[] { "BIOS 1.2", "INSYDE" });
        }
        finally
        {
            bytes.Dispose();
            empty.Dispose();
            text.Dispose();
        }
    }

    /// <summary>The inputs of a method call, as the call to the BMC puts them: a uint8, a uint32, a uint8 array and text.</summary>
    [Fact]
    public void An_input_is_put_in_as_wmi_takes_its_type()
    {
        var number = WmiValues.To((byte)0x2C);
        var size = WmiValues.To(4u);
        var text = WmiValues.To("RequestResponse");
        try
        {
            number.VarType.ShouldBe(VarEnum.VT_UI1);
            size.VarType.ShouldBe(VarEnum.VT_I4);
            text.VarType.ShouldBe(VarEnum.VT_BSTR);
            WmiValues.From(&number, WmiValues.UInt8).ShouldBe((byte)0x2C);
            WmiValues.From(&size, WmiValues.UInt32).ShouldBe(4u);
            WmiValues.From(&text, WmiValues.String).ShouldBe("RequestResponse");
        }
        finally
        {
            number.Dispose();
            size.Dispose();
            text.Dispose();
        }
        Should.Throw<ArgumentException>(() => WmiValues.To(1.5));
    }

    /// <summary>A value in the VARIANT WMI gives for its CIM type.</summary>
    private static ComVariant AsWmiHoldsIt(int cimType, object value) => cimType switch
    {
        WmiValues.UInt32 => ComVariant.CreateRaw(VarEnum.VT_I4, unchecked((int)(uint)value)),
        WmiValues.UInt16 => ComVariant.CreateRaw(VarEnum.VT_I4, (int)(ushort)value),
        WmiValues.UInt8 => ComVariant.CreateRaw(VarEnum.VT_UI1, (byte)value),
        WmiValues.SInt32 => ComVariant.CreateRaw(VarEnum.VT_I4, (int)value),
        WmiValues.SInt16 => ComVariant.CreateRaw(VarEnum.VT_I2, (short)value),
        WmiValues.Boolean => ComVariant.CreateRaw(VarEnum.VT_BOOL, (bool)value ? (short)-1 : (short)0),
        WmiValues.Real64 => ComVariant.CreateRaw(VarEnum.VT_R8, (double)value),
        WmiValues.Char16 => ComVariant.CreateRaw(VarEnum.VT_I2, (short)(char)value),
        _ => ComVariant.Create(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!),
    };

    /// <summary>A VARIANT holding a SAFEARRAY of 32-bit integers, as WMI holds a uint16 or uint32 array.</summary>
    private static ComVariant Array(VarEnum type, int[] items)
    {
        var array = SafeArrayCreateVector((ushort)type, 0, (uint)items.Length);
        SafeArrayAccessData(array, out var data).ShouldBe(0);
        Marshal.Copy(items, 0, data, items.Length);
        SafeArrayUnaccessData(array);
        return ComVariant.CreateRaw(VarEnum.VT_ARRAY | type, array);
    }

    private static ComVariant ArrayOfText(params string[] items)
    {
        var array = SafeArrayCreateVector((ushort)VarEnum.VT_BSTR, 0, (uint)items.Length);
        SafeArrayAccessData(array, out var data).ShouldBe(0);
        for (var index = 0; index < items.Length; index++) Marshal.WriteIntPtr(data, index * IntPtr.Size, Marshal.StringToBSTR(items[index]));
        SafeArrayUnaccessData(array);
        return ComVariant.CreateRaw(VarEnum.VT_ARRAY | VarEnum.VT_BSTR, array);
    }

    [DllImport("oleaut32.dll")]
    private static extern IntPtr SafeArrayCreateVector(ushort type, int lowerBound, uint count);

    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayAccessData(IntPtr array, out IntPtr data);

    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayUnaccessData(IntPtr array);
}
