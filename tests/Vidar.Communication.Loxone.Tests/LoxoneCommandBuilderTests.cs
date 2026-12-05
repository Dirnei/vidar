using Vidar.Communication.Loxone;
using Xunit;
using Vidar.Core.Wire;

public class LoxoneCommandBuilderTests
{
    [Fact] public void Switch_true_is_on()  => Assert.Equal("on",  LoxoneCommandBuilder.Build("switch", true));
    [Fact] public void Switch_false_is_off() => Assert.Equal("off", LoxoneCommandBuilder.Build("switch", false));

    [Fact] public void Light_bool_true_is_on() => Assert.Equal("on", LoxoneCommandBuilder.Build("light", true));
    [Fact] public void Light_number_is_brightness_string() => Assert.Equal("55", LoxoneCommandBuilder.Build("light", 55d));

    private static CapabilityValue Fields(params (string Key, object Value)[] f) => CapabilityValue.From(f.ToDictionary(x => x.Key, x => x.Value));

    [Fact] public void Light_on_field_true_is_on() => Assert.Equal("on", LoxoneCommandBuilder.Build("light", Fields(("on", true))));
    [Fact] public void Light_on_field_false_is_off() => Assert.Equal("off", LoxoneCommandBuilder.Build("light", Fields(("on", false))));
    [Fact] public void Light_brightness_field_is_brightness_string() => Assert.Equal("55", LoxoneCommandBuilder.Build("light", Fields(("brightness", 55d))));
    [Fact] public void Light_brightness_field_accepts_long() => Assert.Equal("55", LoxoneCommandBuilder.Build("light", Fields(("brightness", 55L))));
    [Fact] public void Light_brightness_field_is_clamped() => Assert.Equal("100", LoxoneCommandBuilder.Build("light", Fields(("brightness", 140d))));
    [Fact] public void Light_on_with_brightness_sends_the_brightness() => Assert.Equal("30", LoxoneCommandBuilder.Build("light", Fields(("on", true), ("brightness", 30d))));
    [Fact] public void Light_off_with_brightness_sends_off() => Assert.Equal("off", LoxoneCommandBuilder.Build("light", Fields(("on", false), ("brightness", 30d))));
    [Fact] public void Light_without_a_known_field_is_null() => Assert.Null(LoxoneCommandBuilder.Build("light", Fields(("color_temp", 300d))));

    [Fact] public void Mode_number_is_changeTo_mood_id() => Assert.Equal("changeTo/778", LoxoneCommandBuilder.Build("mode", 778d));

    [Fact] public void Light_color_emits_color_verb() => Assert.Equal("color/#FF8800", LoxoneCommandBuilder.Build("light_color", "#FF8800"));
    [Fact] public void Light_white_emits_white_verb() => Assert.Equal("white/25", LoxoneCommandBuilder.Build("light_white", 25d));
    [Fact] public void Color_temp_emits_temp_verb() => Assert.Equal("temp/3200", LoxoneCommandBuilder.Build("light_color_temp", 3200d));
    [Fact] public void Target_temp_emits_settemp_verb() => Assert.Equal("settemp/21.5", LoxoneCommandBuilder.Build("target_temp", 21.5d));
    [Fact] public void Climate_mode_emits_climatemode_verb() => Assert.Equal("climatemode/1", LoxoneCommandBuilder.Build("climate_mode", 1d));

    [Fact] public void Unknown_key_is_null() => Assert.Null(LoxoneCommandBuilder.Build("smoke", true));
}
