using System.Dynamic;
using System.Text.Json;
using Vidar.Core.Wire;

namespace Vidar.Core.Tests.Wire;

public sealed class CapabilityValueTests
{
    private static string Json(CapabilityValue value) => JsonSerializer.Serialize(value);
    private static CapabilityValue Parse(string json) => JsonSerializer.Deserialize<CapabilityValue>(json)!;

    public static TheoryData<string> NaturalJsonForms => new()
    {
        "21.5", "0", "-3", "true", "false", "\"auto\"", "\"\"", "null",
        "{\"brightness\":50,\"on\":true}",
        "{\"color\":{\"h\":120,\"name\":\"green\"},\"tags\":[\"a\",1,false,null]}",
        "[{\"id\":\"k\",\"active\":true},{\"id\":\"b\",\"active\":false}]",
        "{}", "[]",
    };

    [Theory]
    [MemberData(nameof(NaturalJsonForms))]
    public void EveryKind_RoundTripsThroughItsNaturalJsonForm(string json)
    {
        var value = Parse(json);
        Assert.Equal(json, Json(value));
        Assert.Equal(value, Parse(Json(value)));
    }

    [Fact]
    public void JsonForms_MapToTheirKinds()
    {
        Assert.Equal(CapabilityValueKind.Number, Parse("21.5").Kind);
        Assert.Equal(CapabilityValueKind.Boolean, Parse("true").Kind);
        Assert.Equal(CapabilityValueKind.Text, Parse("\"auto\"").Kind);
        Assert.Equal(CapabilityValueKind.Object, Parse("{\"brightness\":50}").Kind);
        Assert.Equal(CapabilityValueKind.List, Parse("[1]").Kind);
        Assert.Equal(CapabilityValueKind.None, Parse("null").Kind);
        Assert.Same(CapabilityValue.None, Parse("null"));
    }

    [Fact]
    public void NullInsideAnotherType_IsNone_NotANullReference()
    {
        var holder = JsonSerializer.Deserialize<Holder>("{\"Value\":null}")!;
        Assert.NotNull(holder.Value);
        Assert.True(holder.Value.IsNone);
        Assert.Equal("{\"Value\":null}", JsonSerializer.Serialize(new Holder(CapabilityValue.None)));
    }

    private sealed record Holder(CapabilityValue Value);

    public static TheoryData<object> BoxedNumbers => new()
    {
        5, 5L, 5.0, 5.0f, 5m, (short)5, (byte)5, (sbyte)5, (ushort)5, 5u, 5ul,
    };

    [Theory]
    [MemberData(nameof(BoxedNumbers))]
    public void BoxedNumbersOfAnyWidth_BecomeTheSameNumber(object boxed)
    {
        var value = CapabilityValue.From(boxed);

        Assert.Equal(CapabilityValueKind.Number, value.Kind);
        Assert.True(value.TryGetNumber(out var number));
        Assert.Equal(5.0, number);
        Assert.Equal(CapabilityValue.Number(5), value);
        Assert.IsType<double>(value.ToObject());
        Assert.Equal("5", Json(value));
    }

    [Fact]
    public void ImplicitConversions_KeepPlainLiteralsCompiling()
    {
        CapabilityValue number = 21.5;
        CapabilityValue whole = 3;
        CapabilityValue big = 4_000_000_000L;
        CapabilityValue flag = true;
        CapabilityValue text = "auto";
        CapabilityValue nothing = (string?)null;

        Assert.Equal(CapabilityValue.Number(21.5), number);
        Assert.Equal(CapabilityValue.Number(3), whole);
        Assert.Equal(CapabilityValue.Number(4_000_000_000d), big);
        Assert.Equal(CapabilityValue.Boolean(true), flag);
        Assert.Equal(CapabilityValue.Text("auto"), text);
        Assert.True(nothing.IsNone);
    }

    [Fact]
    public void From_ConvertsScalarsAndNull()
    {
        Assert.True(CapabilityValue.From(null).IsNone);
        Assert.Equal(CapabilityValue.Boolean(false), CapabilityValue.From(false));
        Assert.Equal(CapabilityValue.Text("x"), CapabilityValue.From("x"));
        var same = CapabilityValue.Number(1);
        Assert.Same(same, CapabilityValue.From(same));
    }

    [Fact]
    public void From_ConvertsJsonElement()
    {
        using var doc = JsonDocument.Parse("{\"on\":true,\"brightness\":50,\"mode\":\"auto\",\"x\":null,\"list\":[1,\"a\"]}");
        var value = CapabilityValue.From(doc.RootElement);

        Assert.True(value.TryGetField("on", out var on) && on.TryGetBoolean(out var isOn) && isOn);
        Assert.True(value.TryGetField("brightness", out var br) && br.AsInt32() == 50);
        Assert.True(value.TryGetField("mode", out var mode) && mode.TryGetText(out var text) && text == "auto");
        Assert.True(value.TryGetField("x", out var none) && none.IsNone);
        Assert.True(value.TryGetField("list", out var list));
        Assert.Equal(new[] { CapabilityValue.Number(1), CapabilityValue.Text("a") }, list!.Items);
    }

    [Fact]
    public void From_ConvertsNestedDictionariesAndLists()
    {
        var nested = new Dictionary<string, object>
        {
            ["on"] = true,
            ["brightness"] = 50L,
            ["color"] = new Dictionary<string, object> { ["h"] = 120, ["s"] = 0.5 },
            ["labels"] = new Dictionary<string, string> { ["a"] = "b" },
            ["zones"] = new List<object> { new Dictionary<string, object> { ["id"] = "k" } },
        };

        var value = CapabilityValue.From(nested);

        Assert.Equal(CapabilityValueKind.Object, value.Kind);
        Assert.Equal("{\"on\":true,\"brightness\":50,\"color\":{\"h\":120,\"s\":0.5},\"labels\":{\"a\":\"b\"},\"zones\":[{\"id\":\"k\"}]}",
            Json(value));
        // The read-only view a plugin receives converts the same way.
        Assert.Equal(value, CapabilityValue.From((IReadOnlyDictionary<string, object>)nested));
    }

    [Fact]
    public void From_ConvertsWhatAStoredDocumentHolds()
    {
        // The MongoDB object serializer yields ExpandoObject for a document and List<object> for an array.
        dynamic stored = new ExpandoObject();
        stored.on = true;
        stored.level = 7;
        stored.items = new List<object> { 1L, "a" };

        var value = CapabilityValue.From((object)stored);

        Assert.Equal("{\"on\":true,\"level\":7,\"items\":[1,\"a\"]}", Json(value));
    }

    [Theory]
    [InlineData(typeof(DateTime))]
    [InlineData(typeof(Guid))]
    [InlineData(typeof(Uri))]
    public void From_UnsupportedType_ThrowsNamingTheType(Type type)
    {
        object unsupported = type == typeof(Uri) ? new Uri("http://x") : Activator.CreateInstance(type)!;

        var ex = Assert.Throws<ArgumentException>(() => CapabilityValue.From(unsupported));
        Assert.Contains(type.FullName!, ex.Message);
    }

    [Fact]
    public void From_UnsupportedTypeInsideADictionary_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            CapabilityValue.From(new Dictionary<string, object> { ["at"] = DateTime.UtcNow }));
        Assert.Contains("System.DateTime", ex.Message);
    }

    [Fact]
    public void ToObject_ReturnsPlainClrValues()
    {
        Assert.Null(CapabilityValue.None.ToObject());
        Assert.Equal(21.5, Assert.IsType<double>(CapabilityValue.Number(21.5).ToObject()));
        Assert.True(Assert.IsType<bool>(CapabilityValue.Boolean(true).ToObject()));
        Assert.Equal("auto", Assert.IsType<string>(CapabilityValue.Text("auto").ToObject()));

        var obj = Assert.IsType<Dictionary<string, object>>(Parse("{\"on\":true,\"brightness\":50}").ToObject());
        Assert.Equal(true, obj["on"]);
        Assert.Equal(50.0, obj["brightness"]);

        var list = Assert.IsType<List<object>>(Parse("[{\"id\":\"k\"},2]").ToObject());
        Assert.Equal("k", Assert.IsType<Dictionary<string, object>>(list[0])["id"]);
        Assert.Equal(2.0, list[1]);
    }

    [Fact]
    public void Accessors_OnlyAnswerForTheirOwnKind()
    {
        CapabilityValue number = 49.6;
        Assert.True(number.TryGetNumber(out var n));
        Assert.Equal(49.6, n);
        Assert.False(number.TryGetBoolean(out _));
        Assert.False(number.TryGetText(out _));
        Assert.False(number.TryGetField("x", out _));

        CapabilityValue text = "12";
        Assert.False(text.TryGetNumber(out _));
        Assert.Null(text.AsInt32());

        Assert.False(CapabilityValue.None.TryGetNumber(out _));
        Assert.False(Parse("{\"a\":1}").TryGetField("b", out _));
    }

    [Theory]
    [InlineData(49.6, 50)]
    [InlineData(49.4, 49)]
    [InlineData(0.0, 0)]
    [InlineData(-1.6, -2)]
    [InlineData(1e12, int.MaxValue)]
    public void AsInt32_RoundsANumber(double input, int expected) =>
        Assert.Equal(expected, CapabilityValue.Number(input).AsInt32());

    [Fact]
    public void Equality_IsByContent()
    {
        Assert.Equal(Parse("{\"a\":1,\"b\":[true,\"x\"]}"), Parse("{\"b\":[true,\"x\"],\"a\":1}"));
        Assert.NotEqual(Parse("{\"a\":1}"), Parse("{\"a\":2}"));
        Assert.NotEqual(CapabilityValue.Number(1), CapabilityValue.Boolean(true));
        Assert.NotEqual(CapabilityValue.Text("1"), CapabilityValue.Number(1));
        Assert.True(CapabilityValue.Number(0) == 0);
    }

    [Fact]
    public void NonFiniteNumber_IsWrittenAsNull()
    {
        Assert.Equal("null", Json(CapabilityValue.Number(double.NaN)));
        Assert.Equal("null", Json(CapabilityValue.Number(double.PositiveInfinity)));
    }

    [Fact]
    public void ToString_IsReadableInLogs()
    {
        Assert.Equal("auto", CapabilityValue.Text("auto").ToString());
        Assert.Equal("21.5", CapabilityValue.Number(21.5).ToString());
        Assert.Equal("true", CapabilityValue.Boolean(true).ToString());
        Assert.Equal("null", CapabilityValue.None.ToString());
        Assert.Equal("{\"brightness\":50}", Parse("{\"brightness\":50}").ToString());
    }
}
