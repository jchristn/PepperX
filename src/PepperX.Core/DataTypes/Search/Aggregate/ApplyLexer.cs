namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// The expression lexer (<c>aggregate/expr/lexer.rl</c>): longest match over the patterns in the order Ragel lists
    /// them; spaces, unknown punctuation, and control characters are skipped. Offsets are in bytes.
    /// </summary>
    internal static class ApplyLexer
    {
        #region Internal-Methods

        internal static List<ApplyToken> Tokenize(string text)
        {
            byte[] s = Encoding.UTF8.GetBytes(text);
            List<ApplyToken> tokens = new List<ApplyToken>();
            string lastText = "";
            int p = 0;
            while (p < s.Length)
            {
                int numLen = MatchNumber(s, p);
                int propLen = MatchProperty(s, p);
                int symLen = MatchSymbol(s, p);
                int infLen = MatchInf(s, p);
                int strLen = MatchString(s, p);
                int opLen;
                string? op = MatchOperator(s, p, out opLen);
                int best = Math.Max(Math.Max(Math.Max(numLen, propLen), Math.Max(symLen, infLen)), Math.Max(strLen, opLen));
                if (best == 0)
                {
                    p++;
                    continue;
                }
                ApplyToken t = new ApplyToken();
                t.Position = p;
                if (infLen == best && infLen >= symLen && infLen > numLen)
                {
                    t.Type = ApplyToken.Number;
                    lastText = Slice(s, p, best);
                    t.NumberValue = s[p] == '-' ? Double.NegativeInfinity : Double.PositiveInfinity;
                }
                else if (numLen == best)
                {
                    t.Type = ApplyToken.Number;
                    lastText = Slice(s, p, best);
                    t.NumberValue = Double.Parse(lastText, NumberStyles.Float, CultureInfo.InvariantCulture);
                }
                else if (propLen == best)
                {
                    t.Type = ApplyToken.Property;
                    lastText = Slice(s, p + 1, best - 1);
                }
                else if (symLen == best)
                {
                    t.Type = ApplyToken.Symbol;
                    lastText = Slice(s, p, best);
                }
                else if (opLen == best && opLen >= strLen)
                {
                    t.Type = op!;
                }
                else
                {
                    t.Type = ApplyToken.StringLit;
                    lastText = Slice(s, p, best);
                }
                t.Text = lastText;
                tokens.Add(t);
                p += best;
            }
            ApplyToken end = new ApplyToken();
            end.Type = ApplyToken.End;
            end.Text = lastText;
            end.Position = tokens.Count > 0 ? tokens[tokens.Count - 1].Position : 0;
            tokens.Add(end);
            return tokens;
        }

        internal static bool IsPunct(byte c)
        {
            return (c >= 33 && c <= 47) || (c >= 58 && c <= 64) || (c >= 91 && c <= 96) || (c >= 123 && c <= 126);
        }

        internal static bool IsSpace(byte c)
        {
            return c == 32 || (c >= 9 && c <= 13);
        }

        #endregion

        #region Private-Methods

        private static string Slice(byte[] s, int start, int len)
        {
            return Encoding.UTF8.GetString(s, start, len);
        }

        private static bool IsDigit(byte c)
        {
            return c >= '0' && c <= '9';
        }

        private static bool IsAlpha(byte c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        }

        private static bool IsCntrl(byte c)
        {
            return c < 32 || c == 127;
        }

        private static int MatchNumber(byte[] s, int p)
        {
            int i = p;
            if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
            int d = i;
            while (i < s.Length && IsDigit(s[i])) i++;
            if (i == d) return 0;
            int end = i;
            if (i + 1 < s.Length && s[i] == '.' && IsDigit(s[i + 1]))
            {
                i++;
                while (i < s.Length && IsDigit(s[i])) i++;
                end = i;
            }
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                int j = i + 1;
                if (j < s.Length && (s[j] == '+' || s[j] == '-')) j++;
                int k = j;
                while (k < s.Length && IsDigit(s[k])) k++;
                if (k > j) end = k;
            }
            return end - p;
        }

        private static int MatchInf(byte[] s, int p)
        {
            int i = p;
            if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
            if (i + 3 <= s.Length && s[i] == 'i' && s[i + 1] == 'n' && s[i + 2] == 'f') return i + 3 - p;
            return 0;
        }

        private static int MatchSymbol(byte[] s, int p)
        {
            if (p >= s.Length || !IsAlpha(s[p])) return 0;
            int i = p + 1;
            while (i < s.Length && (IsAlpha(s[i]) || IsDigit(s[i]) || s[i] == '_')) i++;
            return i - p;
        }

        private static int MatchProperty(byte[] s, int p)
        {
            if (p >= s.Length || s[p] != '@') return 0;
            int i = p + 1;
            while (i < s.Length)
            {
                byte c = s[i];
                if (c == '\\' && i + 1 < s.Length && (IsPunct(s[i + 1]) || IsSpace(s[i + 1])))
                {
                    i += 2;
                    continue;
                }
                if (c == '_' || (!IsPunct(c) && !IsCntrl(c) && !IsSpace(c)))
                {
                    i++;
                    continue;
                }
                break;
            }
            return i - p > 1 ? i - p : 0;
        }

        private static int MatchString(byte[] s, int p)
        {
            if (p >= s.Length || (s[p] != '"' && s[p] != '\'')) return 0;
            byte q = s[p];
            int i = p + 1;
            while (i < s.Length)
            {
                byte c = s[i];
                if (c == '\\' && i + 1 < s.Length && (IsPunct(s[i + 1]) || IsSpace(s[i + 1])))
                {
                    i += 2;
                    continue;
                }
                if (c == q) return i + 1 - p;
                if (c == '\n') return 0;
                i++;
            }
            return 0;
        }

        private static string? MatchOperator(byte[] s, int p, out int len)
        {
            len = 0;
            if (p >= s.Length) return null;
            byte c = s[p];
            byte n = p + 1 < s.Length ? s[p + 1] : (byte)0;
            if (c == '<' && n == '=') { len = 2; return "<="; }
            if (c == '>' && n == '=') { len = 2; return ">="; }
            if (c == '=' && n == '=') { len = 2; return "=="; }
            if (c == '!' && n == '=') { len = 2; return "!="; }
            if (c == '&' && n == '&') { len = 2; return "&&"; }
            if (c == '|' && n == '|') { len = 2; return "||"; }
            len = 1;
            switch ((char)c)
            {
                case '(': return "(";
                case ')': return ")";
                case '-': return "-";
                case '+': return "+";
                case '/': return "/";
                case '*': return "*";
                case '%': return "%";
                case '^': return "^";
                case ',': return ",";
                case '<': return "<";
                case '>': return ">";
                case '!': return "!";
            }
            len = 0;
            return null;
        }

        #endregion
    }
}
