using PowerLedger.Sensors.Plugs;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>Plan AG: Kasa's local protocol, against the bytes and answers its plugs are documented to give.</summary>
public class KasaProtocolTests
{
    [Fact]
    public void A_question_is_xored_byte_by_byte_from_171_as_the_plugs_expect()
    {
        // softScheck's capture of the sysinfo question starts d0 f2 81 f8 8b ff 9a f7.
        var cipher = KasaProtocol.Encrypt("""{"system":{"get_sysinfo":{}}}""");

        cipher[..8].ShouldBe(new byte[] { 0xd0, 0xf2, 0x81, 0xf8, 0x8b, 0xff, 0x9a, 0xf7 });
        KasaProtocol.Decrypt(cipher).ShouldBe("""{"system":{"get_sysinfo":{}}}""");
    }

    [Fact]
    public void A_question_over_tcp_carries_its_length_first_big_endian()
    {
        var framed = KasaProtocol.Frame(KasaProtocol.AskMeter);

        framed[..4].ShouldBe(new byte[] { 0, 0, 0, (byte)KasaProtocol.AskMeter.Length });
        KasaProtocol.Decrypt(framed.AsSpan(4)).ShouldBe(KasaProtocol.AskMeter);
    }

    [Fact]
    public void An_hs110_of_the_first_hardware_gives_watts_and_kilowatt_hours()
    {
        var answer = KasaProtocol.Parse("""
            {"system":{"get_sysinfo":{"sw_ver":"1.2.6 Build 200727 Rel.121701","hw_ver":"1.0","type":"IOT.SMARTPLUGSWITCH","model":"HS110(EU)",
             "alias":"PC","relay_state":1,"feature":"TIM:ENE","err_code":0}},
             "emeter":{"get_realtime":{"current":0.27,"voltage":231.2,"power":63.1,"total":12.345,"err_code":0}}}
            """);

        answer.ShouldBe(new KasaAnswer("PC", "HS110(EU)", Measures: true, Watts: 63.1, EnergyWh: 12345));
    }

    [Fact]
    public void A_newer_plug_gives_milliwatts_and_watt_hours()
    {
        var answer = KasaProtocol.Parse("""
            {"emeter":{"get_realtime":{"voltage_mv":231200,"current_ma":270,"power_mw":63100,"total_wh":12345,"err_code":0}}}
            """);

        answer.Watts.ShouldNotBeNull().ShouldBe(63.1, 1e-9);
        answer.EnergyWh.ShouldBe(12345);
        answer.Measures.ShouldBeTrue();
    }

    [Fact]
    public void A_plug_without_a_meter_says_so_and_gives_no_watts()
    {
        var answer = KasaProtocol.Parse("""
            {"system":{"get_sysinfo":{"model":"HS100(UK)","alias":"Lamp","feature":"TIM","err_code":0}},
             "emeter":{"err_code":-1,"err_msg":"module not support"}}
            """);

        answer.ShouldBe(new KasaAnswer("Lamp", "HS100(UK)", Measures: false, Watts: null, EnergyWh: null));
    }

    [Fact]
    public void A_meter_that_reports_an_error_gives_no_watts()
    {
        KasaProtocol.Parse("""{"emeter":{"get_realtime":{"power":12,"err_code":-3}}}""").Watts.ShouldBeNull();
    }

    [Fact]
    public void A_power_strip_is_told_apart_by_its_outlets()
    {
        var answer = KasaProtocol.Parse("""
            {"system":{"get_sysinfo":{"model":"HS300(US)","alias":"Desk","feature":"TIM:ENE","children":[{"id":"00","alias":"PC"}],"err_code":0}}}
            """);

        answer.Strip.ShouldBeTrue();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public void Anything_else_is_no_kasa_answer(string text)
    {
        Should.Throw<FormatException>(() => KasaProtocol.Parse(text));
    }
}
