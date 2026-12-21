using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace FileHub.Core.Search;

/// <summary>The Start menu's calculator: + - * / % (remainder) ^ and brackets; × ÷ are accepted.</summary>
public static class Calc
{
    private static readonly Regex Allowed = new(@"^[0-9.+\-*/%^()]+$");
    private static readonly Regex DateLike = new(@"^(\d+-\d+-\d+|\d{4}-\d{1,2})$");   // 2026-12-10 and 2026-12 are file names, not sums

    public static bool TryEval(string text, out double value)
    {
        value = 0;
        string s = text.Replace(" ", "").Replace('×', '*').Replace('÷', '/');
        if (s.Length < 3 || !Allowed.IsMatch(s) || DateLike.IsMatch(s)) return false;
        if (s.Skip(1).All(c => !"+-*/%^".Contains(c))) return false;   // needs an operator (a lone -5 isn't a sum)
        var p = new Parser(s);
        try { value = p.Expr(); } catch { return false; }
        return p.Done && double.IsFinite(value);
    }

    public static string Format(double v) => v.ToString("G12", CultureInfo.CurrentCulture);

    private sealed class Parser(string s)
    {
        private int _i;
        public bool Done => _i == s.Length;
        private bool Eat(char c) { if (_i < s.Length && s[_i] == c) { _i++; return true; } return false; }

        public double Expr()
        {
            double v = Term();
            while (true) { if (Eat('+')) v += Term(); else if (Eat('-')) v -= Term(); else return v; }
        }
        private double Term()
        {
            double v = Unary();
            while (true) { if (Eat('*')) v *= Unary(); else if (Eat('/')) v /= Unary(); else if (Eat('%')) v %= Unary(); else return v; }
        }
        private double Unary() => Eat('-') ? -Unary() : Eat('+') ? Unary() : Power();
        private double Power() { double b = Primary(); return Eat('^') ? Math.Pow(b, Unary()) : b; }   // right to left; -2^2 = -4
        private double Primary()
        {
            if (Eat('(')) { double v = Expr(); if (!Eat(')')) throw new FormatException(); return v; }
            int start = _i;
            while (_i < s.Length && (char.IsDigit(s[_i]) || s[_i] == '.')) _i++;
            return double.Parse(s.AsSpan(start, _i - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        }
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        static double E(string t) => TryEval(t, out var v) ? v : double.NaN;
        Debug.Assert(E("12*7+3") == 87);
        Debug.Assert(E("(1+2)*3") == 9);
        Debug.Assert(E("-2^2") == -4 && E("2^3^2") == 512 && E("2^-1") == 0.5);
        Debug.Assert(E("7/2") == 3.5 && E("10 % 4") == 2 && E("6×7") == 42);
        Debug.Assert(!TryEval("2026-12-10", out _) && !TryEval("-5", out _) && !TryEval("report", out _) && !TryEval("(1+2", out _) && !TryEval("1/0", out _));
    }
}
