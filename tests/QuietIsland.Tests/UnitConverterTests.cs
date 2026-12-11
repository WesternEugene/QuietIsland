using System.Globalization;
using QuietIsland.Core;
using Xunit;

namespace QuietIsland.Tests;

public sealed class UnitConverterTests
{
    // One case per dimension plus the grammar rules: Russian plural forms, case
    // endings, mixed scripts, case-sensitive SI prefixes and compound units.
    [Theory]
    // Length and mass; Russian plural of the result (1 / 2-4 / 5+ / 11-14 / fraction).
    [InlineData("12 дюймов в футы", "1 фут")]
    [InlineData("36 дюймов в футах", "3 фута")]
    [InlineData("60 дюймов в фут", "5 футов")]
    [InlineData("1 фут в дюймы", "12 дюймов")]
    [InlineData("10 см в дюймы", "3.937007874 дюйма")]
    [InlineData("1 cm в inches", "0.3937007874 дюйма")]
    [InlineData("1 inch to cm", "2.54 cm")]
    [InlineData("1 foot to inches", "12 inch")]
    // Temperature scales, negative values and degree prefixes.
    [InlineData("100 градусов Фаренгейта в Цельсия", "37.77777778 °C")]
    [InlineData("100 градусов по Цельсию в градусы по Фаренгейту", "212 °F")]
    [InlineData("−40 °Ф в °С", "-40 °C")]
    [InlineData("273,15 кельвина в °C", "0 °C")]
    [InlineData("32 гр. Фаренгейта в гр. Цельсия", "0 °C")]
    [InlineData("32 degrees Fahrenheit to degrees Celsius", "0 C")]
    [InlineData("0 c to f", "32 F")]
    // Data: decimal and binary prefixes stay distinct; bits and rates.
    [InlineData("1,5МБ в КБ", "1500 КБ")]
    [InlineData("1 мебибайт в кибибайтах", "1024 КиБ")]
    [InlineData("8 мегабит в мегабайты", "1 МБ")]
    [InlineData("1 MiB/s to Mbit/s", "8.388608 Mbit/s")]
    // Area and volume, including squared/cubed lengths.
    [InlineData("10000 см2 в квадратные метры", "1 м²")]
    [InlineData("2 гектара в кв. м", "20000 м²")]
    [InlineData("1 square foot to in^2", "144 in²")]
    [InlineData("1,5 литра в см³", "1500 см³")]
    [InlineData("1 gallon to liters", "3.785411784 L")]
    [InlineData("1 UK gallon to l", "4.54609 L")]
    // Speed, time, pressure, energy, power, angle, frequency, force.
    [InlineData("72 километра в час в м/с", "20 м/с")]
    [InlineData("60 mph to km/h", "96.56064 km/h")]
    [InlineData("90 минут в часы", "1.5 ч")]
    [InlineData("1 атм в кПа", "101.325 кПа")]
    [InlineData("1 mPa to MPa", "1E-09 MPa")]
    [InlineData("1 кВт·ч в кДж", "3600 кДж")]
    [InlineData("1 л. с. в ватт", "735.49875 Вт")]
    [InlineData("180 градусов в радианы", "3.141592654 рад")]
    [InlineData("1 kHz to Hz", "1000 Hz")]
    [InlineData("1 кгс в ньютоны", "9.80665 Н")]
    public void ConversionsBecomeCalculations(string input, string expected)
    {
        var command = CommandParser.Parse(input);
        Assert.Equal(CommandKind.Calculate, command.Kind);
        Assert.Equal(expected, command.Result);
    }

    [Fact]
    public void QueryTextIsKeptWhileSpacingCaseAndTrailingDotsAreIgnored()
    {
        var command = CommandParser.Parse("  2,54СМ.   В   ДЮЙМЫ  ");
        Assert.Equal("2,54СМ.   В   ДЮЙМЫ", command.Text);
        Assert.Equal("1 дюйм", command.Result);
    }

    [Theory]
    [InlineData("10 см в кг")]
    [InlineData("1 м² в м³")]
    [InlineData("1 fl oz to oz")]
    [InlineData("10 smoot to m")]
    [InlineData("100 градусов в Цельсия")]
    [InlineData("10 сантиметров в метры и выход")]
    [InlineData("1.2.3 м в см")]
    [InlineData("10 см в дюймы > calc")]
    public void UnknownOrIncompatibleUnitsRemainSearchQueries(string input)
    {
        var command = CommandParser.Parse(input);
        Assert.Equal(CommandKind.Search, command.Kind);
        Assert.Equal(input, command.Text);
        Assert.Null(command.Result);
    }

    [Fact]
    public void NonFiniteNumbersRemainSearchQueriesWithoutThrowing()
    {
        var command = CommandParser.Parse(new string('9', 400) + " м в см");
        Assert.Equal(CommandKind.Search, command.Kind);
        Assert.Null(command.Result);
    }

    [Theory]
    [InlineData("ru-RU")]
    [InlineData("tr-TR")]
    public void ResultsDoNotDependOnTheCurrentCulture(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            Assert.Equal("1 дюйм", UnitConverter.Convert("2,54 СМ В ДЮЙМЫ"));
            Assert.Equal("2.54 cm", UnitConverter.Convert("1 INCH TO CM"));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}
