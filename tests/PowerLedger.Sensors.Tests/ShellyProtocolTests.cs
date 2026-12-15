using PowerLedger.Sensors.Plugs;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>Plan AG: Shelly's HTTP and RPC answers, as its API documents them for the first generation and the later ones.</summary>
public class ShellyProtocolTests
{
    [Fact]
    public void A_first_generation_plug_says_its_type_and_whether_it_wants_a_password()
    {
        var shelly = ShellyProtocol.Identify("""
            {"type":"SHPLG-S","mac":"A4CF12F3B2C1","auth":true,"fw":"20230913-114008/v1.14.0-gcb84623","discoverable":true,"num_outputs":1,"num_meters":1}
            """);

        shelly.ShouldBe(new ShellyIdentity(Generation: 1, Model: "Shelly Plug S", Name: null, NeedsPassword: true, Measures: true));
    }

    [Fact]
    public void A_first_generation_relay_without_a_meter_measures_nothing()
    {
        ShellyProtocol.Identify("""{"type":"SHSW-1","mac":"A4CF12F3B2C1","auth":false,"num_outputs":1,"num_meters":0}""")
            .ShouldBe(new ShellyIdentity(1, "Shelly SHSW-1", null, false, Measures: false));
    }

    [Fact]
    public void A_later_generation_plug_says_its_generation_name_and_app()
    {
        var shelly = ShellyProtocol.Identify("""
            {"name":"PC plug","id":"shellyplusplugs-e86beae8a5f4","mac":"E86BEAE8A5F4","slot":0,"model":"SNPL-00112EU","gen":2,
             "fw_id":"20231107-164738/1.0.8-g8c7bb8d","ver":"1.0.8","app":"PlugS","auth_en":false,"auth_domain":null}
            """);

        shelly.ShouldBe(new ShellyIdentity(Generation: 2, Model: "Shelly Plus Plug S", Name: "PC plug", NeedsPassword: false, Measures: true));
    }

    [Fact]
    public void A_third_generation_device_of_an_app_not_listed_keeps_its_app_name()
    {
        ShellyProtocol.Identify("""{"name":null,"id":"shellyplugsg3-abc","model":"S3PL-00112EU","gen":3,"app":"PlugSG3","auth_en":true}""")
            .ShouldBe(new ShellyIdentity(3, "Shelly PlugSG3", null, true, true));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"hello":"world"}""")]
    public void Anything_else_is_not_a_shelly(string text)
    {
        Should.Throw<FormatException>(() => ShellyProtocol.Identify(text));
    }

    [Fact]
    public void A_first_generation_status_gives_its_meter_s_watts_and_watt_minutes_as_watt_hours()
    {
        var (watts, energy) = ShellyProtocol.FirstGenerationStatus("""
            {"relays":[{"ison":true}],"meters":[{"power":63.21,"overpower":0.00,"is_valid":true,"timestamp":1697631720,
             "counters":[1053.517,1060.191,1054.432],"total":2381277}],"temperature":30.2}
            """);

        watts.ShouldBe(63.21);
        energy.ShouldNotBeNull().ShouldBe(2381277 / 60.0, 1e-9);
    }

    [Fact]
    public void A_first_generation_energy_meter_gives_its_first_channel()
    {
        var (watts, energy) = ShellyProtocol.FirstGenerationStatus("""
            {"emeters":[{"power":412.5,"reactive":-10.1,"voltage":231.0,"is_valid":true,"total":12345.6,"total_returned":0.0},
                        {"power":5.0,"is_valid":true,"total":1.0}]}
            """);

        (watts, energy).ShouldBe((412.5, 12345.6));
    }

    [Fact]
    public void A_meter_that_says_its_reading_is_not_valid_gives_none()
    {
        ShellyProtocol.FirstGenerationStatus("""{"meters":[{"power":63.21,"is_valid":false,"total":10}]}""").Watts.ShouldBeNull();
    }

    [Fact]
    public void A_later_generation_switch_gives_apower_and_its_energy_counter()
    {
        var (watts, energy) = ShellyProtocol.SwitchStatus("""
            {"id":0,"source":"init","output":true,"apower":63.2,"voltage":231.4,"freq":50.0,"current":0.402,
             "aenergy":{"total":1234.567,"by_minute":[1053.517,1060.191,1054.432],"minute_ts":1697631720},"temperature":{"tC":38.1,"tF":100.6}}
            """);

        (watts, energy).ShouldBe((63.2, 1234.567));
    }

    [Fact]
    public void A_switch_without_a_meter_or_an_rpc_error_gives_no_watts()
    {
        ShellyProtocol.SwitchStatus("""{"id":0,"source":"init","output":true,"temperature":{"tC":38.1}}""").Watts.ShouldBeNull();
        ShellyProtocol.SwitchStatus("""{"code":-105,"message":"Argument 'id', value 0 not found!"}""").Watts.ShouldBeNull();
    }

    [Fact]
    public void A_digest_challenge_is_answered_as_rfc_7616_asks_with_sha_256()
    {
        var challenge = ShellyDigest.Parse("""Digest qop="auth", realm="shellyplusplugs-e86beae8a5f4", nonce="60dc59c6", algorithm=SHA-256""");

        challenge.ShouldNotBeNull();
        var header = challenge.Answer("GET", "/rpc/Switch.GetStatus?id=0", "sec ret", count: 1, clientNonce: "0a4f113b");

        header.ShouldBe(
            "username=\"admin\", realm=\"shellyplusplugs-e86beae8a5f4\", nonce=\"60dc59c6\", uri=\"/rpc/Switch.GetStatus?id=0\", "
            + "algorithm=SHA-256, response=\"c6fe1d7fc3e5306d2fd4c0627c053a4b0d2b85ed18a54dc7978412b1d20cf121\", qop=auth, nc=00000001, cnonce=\"0a4f113b\"");
        challenge.Answer("GET", "/rpc/Switch.GetStatus?id=0", "sec ret", count: 2, clientNonce: "0a4f113b")
            .ShouldContain("response=\"200223b8c0fbef571421c50048e8595e5053d4ce382fcc3ce4dea323a9819ae9\"");
    }

    [Theory]
    [InlineData("Basic realm=\"x\"")]
    [InlineData("Digest realm=\"x\", nonce=\"y\", algorithm=MD5")]
    [InlineData("Digest realm=\"x\"")]
    public void A_challenge_shelly_never_sends_is_not_answered(string header)
    {
        ShellyDigest.Parse(header).ShouldBeNull();
    }
}
