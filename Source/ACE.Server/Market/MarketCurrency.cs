using System;
using System.Collections.Generic;
using System.Globalization;

using ACE.Entity.Enum.Properties;

namespace ACE.Server.Market
{
    /// <summary>The currencies the player market trades in at launch. The numbers are stored in market tables: never renumber.</summary>
    public enum MarketCurrency
    {
        Pyreals = 1,
        Luminance = 2,
        EnlightenedCoins = 3,
    }

    public static class MarketCurrencies
    {
        public static readonly IReadOnlyList<MarketCurrency> All = new[] { MarketCurrency.Pyreals, MarketCurrency.Luminance, MarketCurrency.EnlightenedCoins };

        /// <summary>The bank property a currency is deposited from and withdrawn to.</summary>
        public static PropertyInt64 BankProperty(MarketCurrency c) => c switch
        {
            MarketCurrency.Pyreals => PropertyInt64.BankedPyreals,
            MarketCurrency.Luminance => PropertyInt64.BankedLuminance,
            MarketCurrency.EnlightenedCoins => PropertyInt64.BankedEnlightenedCoins,
            _ => throw new ArgumentOutOfRangeException(nameof(c)),
        };

        public static string Name(MarketCurrency c) => c switch
        {
            MarketCurrency.Pyreals => "Pyreals",
            MarketCurrency.Luminance => "Luminance",
            MarketCurrency.EnlightenedCoins => "Enlightened Coins",
            _ => c.ToString(),
        };

        /// <summary>Short unit for prices: py, lum, EC.</summary>
        public static string Unit(MarketCurrency c) => c switch
        {
            MarketCurrency.Pyreals => "py",
            MarketCurrency.Luminance => "lum",
            MarketCurrency.EnlightenedCoins => "EC",
            _ => c.ToString(),
        };

        public static bool IsDefined(int value) => Enum.IsDefined(typeof(MarketCurrency), value);

        /// <summary>Reads py / pyreal(s) / lum / luminance / ec / coins / enlightened.</summary>
        public static bool TryParse(string s, out MarketCurrency currency)
        {
            currency = default;
            if (string.IsNullOrWhiteSpace(s))
                return false;
            switch (s.Trim().ToLowerInvariant())
            {
                case "py": case "pyr": case "pyreal": case "pyreals": case "p":
                    currency = MarketCurrency.Pyreals; return true;
                case "lum": case "lumi": case "luminance": case "l":
                    currency = MarketCurrency.Luminance; return true;
                case "ec": case "ecs": case "coin": case "coins": case "enlightened": case "enlightenedcoins":
                    currency = MarketCurrency.EnlightenedCoins; return true;
                default:
                    return false;
            }
        }

        /// <summary>Reads an amount like 1500000, 1,500,000, 1.5M, 500B, 2T, 25k. Positive whole numbers only.</summary>
        public static bool TryParseAmount(string s, out long amount)
        {
            amount = 0;
            if (string.IsNullOrWhiteSpace(s))
                return false;
            s = s.Trim();
            // commas only as thousands separators: "1,500,000" is fine, "1,5M" (a typo for 1.5M) is refused
            if (s.Contains(',') && !System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d{1,3}(,\d{3})+(\.\d+)?[kmbtKMBT]?$"))
                return false;
            s = s.Replace(",", "").Replace("_", "");
            if (s.Length == 0)
                return false;
            decimal mult = 1;
            var last = char.ToLowerInvariant(s[^1]);
            switch (last)
            {
                case 'k': mult = 1_000m; break;
                case 'm': mult = 1_000_000m; break;
                case 'b': mult = 1_000_000_000m; break;
                case 't': mult = 1_000_000_000_000m; break;
            }
            if (mult != 1)
                s = s[..^1];
            if (s.Length == 0)
                return false;
            // decimal.TryParse rounds digits past its precision: refuse more fraction digits than the suffix can carry
            // ("1.5m" fine, "1.0000001k" or "1.5" without a suffix refused), ignoring trailing zeros
            var dot = s.IndexOf('.');
            if (dot >= 0)
            {
                var allowed = mult switch { 1_000m => 3, 1_000_000m => 6, 1_000_000_000m => 9, 1_000_000_000_000m => 12, _ => 0 };
                if (s[(dot + 1)..].TrimEnd('0').Length > allowed)
                    return false;
            }
            if (!decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n))
                return false;
            decimal v;
            try { v = n * mult; } catch (OverflowException) { return false; }
            if (v <= 0 || v != decimal.Truncate(v) || v > long.MaxValue)
                return false;
            amount = (long)v;
            return true;
        }

        /// <summary>Short display: 1.25B, 380B, 2T, 25. ASCII only.</summary>
        public static string Short(long n)
        {
            static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
            var a = Math.Abs((double)n);
            if (a >= 1e12) return F(n / 1e12) + "T";
            if (a >= 1e9) return F(n / 1e9) + "B";
            if (a >= 1e6) return F(n / 1e6) + "M";
            if (a >= 1e4) return F(n / 1e3) + "k";
            return n.ToString("N0", CultureInfo.InvariantCulture);
        }

        public static string Format(long n, MarketCurrency c) => $"{Short(n)} {Unit(c)}";

        /// <summary>Every digit with thousands commas, e.g. 1,501,000 py. ASCII only.</summary>
        public static string Exact(long n, MarketCurrency c) => $"{n.ToString("N0", CultureInfo.InvariantCulture)} {Unit(c)}";
    }
}
