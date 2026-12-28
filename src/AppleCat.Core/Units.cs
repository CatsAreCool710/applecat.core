// AppleCat.Core, what AppleCat does on every system
// Copyright (C) 2026 Jeremiah Ticket
//
// This program is free software: you can redistribute it and/or modify it under
// the terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version.
//
// This program is distributed in the hope that it will be useful, but WITHOUT ANY
// WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
// PARTICULAR PURPOSE. See the GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License along with
// this program. If not, see <https://www.gnu.org/licenses/>.
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;

namespace AppleCat.Core;

/// <summary>What something is measured in.</summary>
/// <param name="Name">For more than one of them, such as miles.</param>
/// <param name="One">Such as mile.</param>
/// <param name="Kind">distance, weight, temperature, volume or speed. Only those of one kind can become each other.</param>
/// <param name="Usual">What people who use other units want it in.</param>
public sealed record Unit(string Name, string One, string Kind, string Usual)
{
    internal ImmutableArray<string> Others { get; init; } = [];

    /// <summary>How many of the kind's first unit it is.</summary>
    internal double Size { get; init; } = 1;

    /// <summary>What the first unit is ahead of it by, as temperatures don't all begin at the same cold.</summary>
    internal double Offset { get; init; }

    /// <summary>The least that there can be: nothing for most, and the greatest cold for temperatures.</summary>
    public double Least => Offset == 0 ? 0 : -Offset;
}

/// <summary>Converts between units, for scripts and plugins.</summary>
public static class Units
{
    public static ImmutableArray<Unit> All { get; } =
    [
        New("distance", "millimeters", "millimeter", 0.001, "inches", "mm millimetre millimetres"),
        New("distance", "centimeters", "centimeter", 0.01, "inches", "cm centimetre centimetres"),
        New("distance", "meters", "meter", 1, "feet", "m metre metres"),
        New("distance", "kilometers", "kilometer", 1000, "miles", "km kms kilometre kilometres"),
        New("distance", "inches", "inch", 0.0254, "centimeters", "in \""),
        New("distance", "feet", "foot", 0.3048, "meters", "ft '"),
        New("distance", "yards", "yard", 0.9144, "meters", "yd yds"),
        New("distance", "miles", "mile", 1609.344, "kilometers", "mi"),
        New("distance", "nautical miles", "nautical mile", 1852, "kilometers", "nmi"),

        New("weight", "milligrams", "milligram", 0.001, "grams", "mg"),
        New("weight", "grams", "gram", 1, "ounces", "g gramme grammes"),
        New("weight", "kilograms", "kilogram", 1000, "pounds", "kg kgs kilo kilos"),
        New("weight", "tonnes", "tonne", 1_000_000, "pounds", "t"),
        New("weight", "ounces", "ounce", 28.349523125, "grams", "oz"),
        New("weight", "pounds", "pound", 453.59237, "kilograms", "lb lbs"),
        New("weight", "stone", "stone", 6350.29318, "kilograms", "st stones"),

        New("temperature", "degrees Celsius", "degree Celsius", 1, "degrees Fahrenheit", "c celsius centigrade") with { Offset = 273.15 },
        New("temperature", "degrees Fahrenheit", "degree Fahrenheit", 1 / 1.8, "degrees Celsius", "f fahrenheit") with { Offset = 459.67 },
        New("temperature", "kelvin", "kelvin", 1, "degrees Celsius", "k kelvins"),

        New("volume", "milliliters", "milliliter", 0.001, "US fluid ounces", "ml millilitre millilitres"),
        New("volume", "liters", "liter", 1, "US gallons", "l litre litres"),
        New("volume", "US fluid ounces", "US fluid ounce", 0.0295735295625, "milliliters", "floz fluidounce fluidounces"),
        New("volume", "US cups", "US cup", 0.2365882365, "milliliters", "cup cups"),
        New("volume", "US pints", "US pint", 0.473176473, "liters", "pint pints pt"),
        New("volume", "US gallons", "US gallon", 3.785411784, "liters", "gallon gallons gal"),
        New("volume", "imperial pints", "imperial pint", 0.56826125, "liters", "ukpint ukpints"),
        New("volume", "imperial gallons", "imperial gallon", 4.54609, "liters", "ukgallon ukgallons"),

        New("speed", "meters a second", "meter a second", 1, "miles an hour", "m/s mps"),
        New("speed", "kilometers an hour", "kilometer an hour", 1 / 3.6, "miles an hour", "km/h kmh kph"),
        New("speed", "miles an hour", "mile an hour", 0.44704, "kilometers an hour", "mph mi/h"),
        New("speed", "knots", "knot", 1852 / 3600.0, "kilometers an hour", "kn kt kts"),
    ];

    private static Unit New(string kind, string name, string one, double size, string usual, string others) =>
        new(name, one, kind, usual) { Size = size, Others = [Bare(name), Bare(one), .. others.Split(' ')] };

    private static string Bare(string name) => string.Concat(name.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();

    /// <summary>The one that is called that, such as km, miles or °F. Null for none.</summary>
    public static Unit? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var bare = Bare(name).TrimEnd('.');
        bare = bare.StartsWith('°') ? bare[1..] : bare;
        return All.FirstOrDefault(u => u.Others.Contains(bare)) ?? (bare.StartsWith("degree", StringComparison.Ordinal) ? Find(bare[(bare.StartsWith("degrees", StringComparison.Ordinal) ? 7 : 6)..]) : null);
    }

    /// <summary>How much it is in the other unit. Null when one of them isn't known, they are of different kinds, or there can't be as little as that.</summary>
    public static double? Convert(double value, string from, string to) => Find(from) is { } one && Find(to) is { } other ? Convert(value, one, other) : null;

    /// <summary>How much it is in the other unit. Null when they are of different kinds, or there can't be as little as that.</summary>
    public static double? Convert(double value, Unit from, Unit to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        return from.Kind != to.Kind || !(value >= from.Least) ? null : from == to ? value : ((value + from.Offset) * from.Size / to.Size) - to.Offset;
    }

    /// <summary>5 miles, 1 mile. Two decimals are enough, but something small keeps its first three digits.</summary>
    public static string Say(double value, Unit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        var number = value == 0 || Math.Abs(value) >= 1 ? Phrases.Number(value, 2) : Phrases.Number(value, Math.Min(15, 2 - (int)Math.Floor(Math.Log10(Math.Abs(value)))));
        return $"{number} {(number == "1" ? unit.One : unit.Name)}";
    }
}
