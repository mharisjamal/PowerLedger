using PowerLedger.Contracts;
using PowerLedger.Sensors.Plugs;
using Shouldly;

namespace PowerLedger.Sensors.Tests;

/// <summary>Plan AG: Home Assistant's REST states, as its developer documentation gives them.</summary>
public class HomeAssistantProtocolTests
{
    private const string PowerState = """
        {"entity_id":"sensor.pc_plug_power","state":"63.2","attributes":{"state_class":"measurement","unit_of_measurement":"W",
         "device_class":"power","friendly_name":"PC plug Power"},"last_changed":"2026-10-18T10:02:11.123+00:00",
         "last_updated":"2026-10-18T10:02:11.123+00:00","context":{"id":"01HC","parent_id":null,"user_id":null}}
        """;

    [Fact]
    public void A_power_sensor_s_state_is_its_watts()
    {
        var state = HomeAssistantProtocol.State(PowerState);

        state.ShouldBe(new HomeAssistantState("sensor.pc_plug_power", "PC plug Power", "63.2", "W", "power"));
        HomeAssistantProtocol.Watts(state).ShouldBe(63.2);
    }

    [Theory]
    [InlineData("0.25", "kW", 250.0)]
    [InlineData("63200", "mW", 63.2)]
    [InlineData("63.2", "W", 63.2)]
    public void Kilowatts_and_milliwatts_are_turned_into_watts(string value, string unit, double watts)
    {
        HomeAssistantProtocol.Watts(new HomeAssistantState("sensor.x", "X", value, unit, "power")).ShouldBe(watts, 1e-9);
    }

    [Theory]
    [InlineData("unavailable", "W", "Home Assistant has no reading from X just now: it says unavailable.")]
    [InlineData("unknown", "W", "Home Assistant has no reading from X just now: it says unknown.")]
    [InlineData("12.5", "kWh", "X is an energy sensor (kWh). Choose a power sensor, in watts.")]
    [InlineData("on", "", "X gives no watts. Choose a power sensor, in watts.")]
    [InlineData("-5", "W", "X gives no watts. Choose a power sensor, in watts.")]
    public void A_state_that_is_no_reading_in_watts_says_why(string value, string unit, string said)
    {
        Should.Throw<PlugException>(() => HomeAssistantProtocol.Watts(new HomeAssistantState("sensor.x", "X", value, unit, null)))
            .Message.ShouldBe(said);
    }

    [Theory]
    [InlineData("12.345", "kWh", 12345.0)]
    [InlineData("812", "Wh", 812.0)]
    [InlineData("0.5", "MWh", 500000.0)]
    public void An_energy_sensor_s_state_is_its_watt_hours(string value, string unit, double wh)
    {
        HomeAssistantProtocol.EnergyWh(new HomeAssistantState("sensor.e", "E", value, unit, "energy")).ShouldNotBeNull().ShouldBe(wh, 1e-6);
    }

    [Fact]
    public void An_energy_sensor_with_no_reading_gives_none()
    {
        HomeAssistantProtocol.EnergyWh(new HomeAssistantState("sensor.e", "E", "unavailable", "kWh", "energy")).ShouldBeNull();
    }

    [Fact]
    public void The_sensors_listed_are_the_power_ones_by_name_then_the_energy_ones_and_nothing_else()
    {
        var sensors = HomeAssistantProtocol.Sensors("""
            [{"entity_id":"sensor.pc_plug_power","state":"63.2","attributes":{"unit_of_measurement":"W","device_class":"power","friendly_name":"PC plug Power"}},
             {"entity_id":"sensor.pc_plug_energy","state":"12.3","attributes":{"unit_of_measurement":"kWh","device_class":"energy","friendly_name":"PC plug Energy"}},
             {"entity_id":"sensor.fridge_power","state":"80","attributes":{"unit_of_measurement":"W","friendly_name":"Fridge power"}},
             {"entity_id":"sensor.outside_temperature","state":"12","attributes":{"unit_of_measurement":"°C","device_class":"temperature"}},
             {"entity_id":"switch.pc_plug","state":"on","attributes":{"friendly_name":"PC plug"}},
             {"entity_id":"sensor.solar_power","state":"1.2","attributes":{"unit_of_measurement":"kW","device_class":"power"}}]
            """);

        sensors.ShouldBe([
            new PlugSensor("sensor.fridge_power", "Fridge power", "W", Energy: false, "80"),
            new PlugSensor("sensor.pc_plug_power", "PC plug Power", "W", Energy: false, "63.2"),
            new PlugSensor("sensor.solar_power", "sensor.solar_power", "kW", Energy: false, "1.2"),
            new PlugSensor("sensor.pc_plug_energy", "PC plug Energy", "kWh", Energy: true, "12.3"),
        ]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"message":"Entity not found."}""")]
    public void Anything_else_is_no_state(string text)
    {
        Should.Throw<FormatException>(() => HomeAssistantProtocol.State(text));
    }
}
