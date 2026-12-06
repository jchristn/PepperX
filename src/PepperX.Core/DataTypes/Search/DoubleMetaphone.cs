namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Text;

    /// <summary>
    /// Double Metaphone as RediSearch 8.12.1 uses it for <c>PHONETIC dm:*</c> fields (<c>deps/phonetics</c>), and
    /// RediSearch's phonetic term form: the code with a leading <see cref="PhoneticPrefix"/>
    /// (<c>PhoneticManager_ExpandPhonetics</c>).
    /// <para>An exact port of <c>double_metaphone.c</c> (Text-DoubleMetaphone 0.07): it works on the word's UTF-8
    /// bytes, upper-cases ASCII letters only, and has no Latin-1 cases (RediSearch compiles them out), so non-ASCII
    /// bytes are skipped. Codes are at most four characters.</para>
    /// </summary>
    public static class DoubleMetaphone
    {
        #region Public-Members

        /// <summary>
        /// The prefix of a phonetic term in the index and in an expanded query (<c>PHONETIC_PREFIX</c>).
        /// </summary>
        public static char PhoneticPrefix { get; } = '<';

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode a word.
        /// </summary>
        /// <param name="word">Word.</param>
        /// <param name="primary">Primary code (possibly empty).</param>
        /// <param name="secondary">Secondary code (possibly empty).</param>
        public static void Encode(string word, out string primary, out string secondary)
        {
            if (word == null) throw new ArgumentNullException(nameof(word));
            byte[] raw = Encoding.UTF8.GetBytes(word);
            int nul = Array.IndexOf(raw, (byte)0);
            int length = nul >= 0 ? nul : raw.Length;
            Encoder e = new Encoder(raw, length);
            e.Run();
            primary = e.Primary.Length > 4 ? e.Primary.ToString(0, 4) : e.Primary.ToString();
            secondary = e.Secondary.Length > 4 ? e.Secondary.ToString(0, 4) : e.Secondary.ToString();
        }

        /// <summary>
        /// The primary phonetic term for a word as RediSearch indexes and expands it (<c>&lt;</c> plus the
        /// primary code), or null when there is none (the primary code is empty).
        /// </summary>
        /// <param name="word">Word.</param>
        /// <returns>Phonetic term or null.</returns>
        public static string? PrimaryTerm(string word)
        {
            string primary;
            string secondary;
            Encode(word, out primary, out secondary);
            if (primary.Length == 0) return null;
            return PhoneticPrefix + primary;
        }

        /// <summary>
        /// The secondary phonetic term for a word (<c>&lt;</c> plus the secondary code), or null when there is none.
        /// </summary>
        /// <param name="word">Word.</param>
        /// <returns>Phonetic term or null.</returns>
        public static string? SecondaryTerm(string word)
        {
            string primary;
            string secondary;
            Encode(word, out primary, out secondary);
            if (secondary.Length == 0) return null;
            return PhoneticPrefix + secondary;
        }

        #endregion

        #region Private-Classes

        private sealed class Encoder
        {
            internal StringBuilder Primary { get; } = new StringBuilder();

            internal StringBuilder Secondary { get; } = new StringBuilder();

            private readonly byte[] _S;
            private readonly int _Length;
            private readonly int _Last;

            internal Encoder(byte[] raw, int length)
            {
                _Length = length;
                _Last = length - 1;
                _S = new byte[length + 5];
                for (int i = 0; i < length; i++)
                {
                    byte b = raw[i];
                    if (b >= (byte)'a' && b <= (byte)'z') b = (byte)(b - 32);
                    _S[i] = b;
                }
                for (int i = length; i < _S.Length; i++) _S[i] = (byte)' ';
            }

            private void Add(string p, string s)
            {
                Primary.Append(p);
                Secondary.Append(s);
            }

            private void Add(string both)
            {
                Primary.Append(both);
                Secondary.Append(both);
            }

            private char At(int pos)
            {
                if (pos < 0 || pos >= _S.Length) return '\0';
                return (char)_S[pos];
            }

            private bool IsVowel(int pos)
            {
                if (pos < 0 || pos >= _S.Length) return false;
                char c = (char)_S[pos];
                return c == 'A' || c == 'E' || c == 'I' || c == 'O' || c == 'U' || c == 'Y';
            }

            private bool Contains(string needle)
            {
                for (int i = 0; i + needle.Length <= _S.Length; i++)
                {
                    bool ok = true;
                    for (int j = 0; j < needle.Length; j++)
                    {
                        if (_S[i + j] != (byte)needle[j])
                        {
                            ok = false;
                            break;
                        }
                    }
                    if (ok) return true;
                }
                return false;
            }

            private bool SlavoGermanic()
            {
                return Contains("W") || Contains("K") || Contains("CZ") || Contains("WITZ");
            }

            private bool StringAt(int start, int length, params string[] tests)
            {
                if (start < 0 || start >= _S.Length) return false;
                for (int t = 0; t < tests.Length; t++)
                {
                    string test = tests[t];
                    bool ok = true;
                    for (int j = 0; j < length; j++)
                    {
                        int a = start + j < _S.Length ? _S[start + j] : 0;
                        int b = j < test.Length ? test[j] : 0;
                        if (a != b)
                        {
                            ok = false;
                            break;
                        }
                        if (a == 0) break;
                    }
                    if (ok) return true;
                }
                return false;
            }

            internal void Run()
            {
                int current = 0;
                int length = _Length;
                int last = _Last;

                if (StringAt(0, 2, "GN", "KN", "PN", "WR", "PS")) current += 1;

                if (At(0) == 'X')
                {
                    Add("S");
                    current += 1;
                }

                while (Primary.Length < 4 || Secondary.Length < 4)
                {
                    if (current >= length) break;

                    switch (At(current))
                    {
                        case 'A':
                        case 'E':
                        case 'I':
                        case 'O':
                        case 'U':
                        case 'Y':
                            if (current == 0) Add("A");
                            current += 1;
                            break;

                        case 'B':
                            Add("P");
                            if (At(current + 1) == 'B') current += 2;
                            else current += 1;
                            break;

                        case 'C':
                            current = DoC(current);
                            break;

                        case 'D':
                            if (StringAt(current, 2, "DG"))
                            {
                                if (StringAt(current + 2, 1, "I", "E", "Y"))
                                {
                                    Add("J");
                                    current += 3;
                                    break;
                                }
                                Add("TK");
                                current += 2;
                                break;
                            }
                            if (StringAt(current, 2, "DT", "DD"))
                            {
                                Add("T");
                                current += 2;
                                break;
                            }
                            Add("T");
                            current += 1;
                            break;

                        case 'F':
                            if (At(current + 1) == 'F') current += 2;
                            else current += 1;
                            Add("F");
                            break;

                        case 'G':
                            current = DoG(current);
                            break;

                        case 'H':
                            if ((current == 0 || IsVowel(current - 1)) && IsVowel(current + 1))
                            {
                                Add("H");
                                current += 2;
                            }
                            else
                            {
                                current += 1;
                            }
                            break;

                        case 'J':
                            current = DoJ(current, last);
                            break;

                        case 'K':
                            if (At(current + 1) == 'K') current += 2;
                            else current += 1;
                            Add("K");
                            break;

                        case 'L':
                            if (At(current + 1) == 'L')
                            {
                                if ((current == (length - 3) && StringAt(current - 1, 4, "ILLO", "ILLA", "ALLE"))
                                    || ((StringAt(last - 1, 2, "AS", "OS") || StringAt(last, 1, "A", "O"))
                                        && StringAt(current - 1, 4, "ALLE")))
                                {
                                    Add("L", "");
                                    current += 2;
                                    break;
                                }
                                current += 2;
                            }
                            else
                            {
                                current += 1;
                            }
                            Add("L");
                            break;

                        case 'M':
                            if ((StringAt(current - 1, 3, "UMB") && ((current + 1) == last || StringAt(current + 2, 2, "ER")))
                                || At(current + 1) == 'M')
                                current += 2;
                            else
                                current += 1;
                            Add("M");
                            break;

                        case 'N':
                            if (At(current + 1) == 'N') current += 2;
                            else current += 1;
                            Add("N");
                            break;

                        case 'P':
                            if (At(current + 1) == 'H')
                            {
                                Add("F");
                                current += 2;
                                break;
                            }
                            if (StringAt(current + 1, 1, "P", "B")) current += 2;
                            else current += 1;
                            Add("P");
                            break;

                        case 'Q':
                            if (At(current + 1) == 'Q') current += 2;
                            else current += 1;
                            Add("K");
                            break;

                        case 'R':
                            if (current == last && !SlavoGermanic() && StringAt(current - 2, 2, "IE")
                                && !StringAt(current - 4, 2, "ME", "MA"))
                                Add("", "R");
                            else
                                Add("R");
                            if (At(current + 1) == 'R') current += 2;
                            else current += 1;
                            break;

                        case 'S':
                            current = DoS(current, last);
                            break;

                        case 'T':
                            if (StringAt(current, 4, "TION"))
                            {
                                Add("X");
                                current += 3;
                                break;
                            }
                            if (StringAt(current, 3, "TIA", "TCH"))
                            {
                                Add("X");
                                current += 3;
                                break;
                            }
                            if (StringAt(current, 2, "TH") || StringAt(current, 3, "TTH"))
                            {
                                if (StringAt(current + 2, 2, "OM", "AM") || StringAt(0, 4, "VAN ", "VON ") || StringAt(0, 3, "SCH"))
                                    Add("T");
                                else
                                    Add("0", "T");
                                current += 2;
                                break;
                            }
                            if (StringAt(current + 1, 1, "T", "D")) current += 2;
                            else current += 1;
                            Add("T");
                            break;

                        case 'V':
                            if (At(current + 1) == 'V') current += 2;
                            else current += 1;
                            Add("F");
                            break;

                        case 'W':
                            current = DoW(current, last);
                            break;

                        case 'X':
                            if (!(current == last && (StringAt(current - 3, 3, "IAU", "EAU") || StringAt(current - 2, 2, "AU", "OU"))))
                                Add("KS");
                            if (StringAt(current + 1, 1, "C", "X")) current += 2;
                            else current += 1;
                            break;

                        case 'Z':
                            if (At(current + 1) == 'H')
                            {
                                Add("J");
                                current += 2;
                                break;
                            }
                            else if (StringAt(current + 1, 2, "ZO", "ZI", "ZA")
                                || (SlavoGermanic() && current > 0 && At(current - 1) != 'T'))
                            {
                                Add("S", "TS");
                            }
                            else
                            {
                                Add("S");
                            }
                            if (At(current + 1) == 'Z') current += 2;
                            else current += 1;
                            break;

                        default:
                            current += 1;
                            break;
                    }
                }
            }

            private int DoC(int current)
            {
                if (current > 1 && !IsVowel(current - 2) && StringAt(current - 1, 3, "ACH")
                    && At(current + 2) != 'I'
                    && (At(current + 2) != 'E' || StringAt(current - 2, 6, "BACHER", "MACHER")))
                {
                    Add("K");
                    return current + 2;
                }

                if (current == 0 && StringAt(current, 6, "CAESAR"))
                {
                    Add("S");
                    return current + 2;
                }

                if (StringAt(current, 4, "CHIA"))
                {
                    Add("K");
                    return current + 2;
                }

                if (StringAt(current, 2, "CH"))
                {
                    if (current > 0 && StringAt(current, 4, "CHAE"))
                    {
                        Add("K", "X");
                        return current + 2;
                    }

                    if (current == 0
                        && (StringAt(current + 1, 5, "HARAC", "HARIS") || StringAt(current + 1, 3, "HOR", "HYM", "HIA", "HEM"))
                        && !StringAt(0, 5, "CHORE"))
                    {
                        Add("K");
                        return current + 2;
                    }

                    if ((StringAt(0, 4, "VAN ", "VON ") || StringAt(0, 3, "SCH"))
                        || StringAt(current - 2, 6, "ORCHES", "ARCHIT", "ORCHID")
                        || StringAt(current + 2, 1, "T", "S")
                        || ((StringAt(current - 1, 1, "A", "O", "U", "E") || current == 0)
                            && StringAt(current + 2, 1, "L", "R", "N", "M", "B", "H", "F", "V", "W", " ")))
                    {
                        Add("K");
                    }
                    else
                    {
                        if (current > 0)
                        {
                            if (StringAt(0, 2, "MC")) Add("K");
                            else Add("X", "K");
                        }
                        else
                        {
                            Add("X");
                        }
                    }
                    return current + 2;
                }

                if (StringAt(current, 2, "CZ") && !StringAt(current - 2, 4, "WICZ"))
                {
                    Add("S", "X");
                    return current + 2;
                }

                if (StringAt(current + 1, 3, "CIA"))
                {
                    Add("X");
                    return current + 3;
                }

                if (StringAt(current, 2, "CC") && !(current == 1 && At(0) == 'M'))
                {
                    if (StringAt(current + 2, 1, "I", "E", "H") && !StringAt(current + 2, 2, "HU"))
                    {
                        if ((current == 1 && At(current - 1) == 'A') || StringAt(current - 1, 5, "UCCEE", "UCCES"))
                            Add("KS");
                        else
                            Add("X");
                        return current + 3;
                    }
                    Add("K");
                    return current + 2;
                }

                if (StringAt(current, 2, "CK", "CG", "CQ"))
                {
                    Add("K");
                    return current + 2;
                }

                if (StringAt(current, 2, "CI", "CE", "CY"))
                {
                    if (StringAt(current, 3, "CIO", "CIE", "CIA")) Add("S", "X");
                    else Add("S");
                    return current + 2;
                }

                Add("K");
                if (StringAt(current + 1, 2, " C", " Q", " G")) return current + 3;
                if (StringAt(current + 1, 1, "C", "K", "Q") && !StringAt(current + 1, 2, "CE", "CI")) return current + 2;
                return current + 1;
            }

            private int DoG(int current)
            {
                if (At(current + 1) == 'H')
                {
                    if (current > 0 && !IsVowel(current - 1))
                    {
                        Add("K");
                        return current + 2;
                    }

                    if (current < 3)
                    {
                        if (current == 0)
                        {
                            if (At(current + 2) == 'I') Add("J");
                            else Add("K");
                            return current + 2;
                        }
                    }

                    if ((current > 1 && StringAt(current - 2, 1, "B", "H", "D"))
                        || (current > 2 && StringAt(current - 3, 1, "B", "H", "D"))
                        || (current > 3 && StringAt(current - 4, 1, "B", "H")))
                    {
                        return current + 2;
                    }

                    if (current > 2 && At(current - 1) == 'U' && StringAt(current - 3, 1, "C", "G", "L", "R", "T"))
                        Add("F");
                    else if (current > 0 && At(current - 1) != 'I')
                        Add("K");
                    return current + 2;
                }

                if (At(current + 1) == 'N')
                {
                    if (current == 1 && IsVowel(0) && !SlavoGermanic())
                        Add("KN", "N");
                    else if (!StringAt(current + 2, 2, "EY") && At(current + 1) != 'Y' && !SlavoGermanic())
                        Add("N", "KN");
                    else
                        Add("KN");
                    return current + 2;
                }

                if (StringAt(current + 1, 2, "LI") && !SlavoGermanic())
                {
                    Add("KL", "L");
                    return current + 2;
                }

                if (current == 0 && (At(current + 1) == 'Y'
                    || StringAt(current + 1, 2, "ES", "EP", "EB", "EL", "EY", "IB", "IL", "IN", "IE", "EI", "ER")))
                {
                    Add("K", "J");
                    return current + 2;
                }

                if ((StringAt(current + 1, 2, "ER") || At(current + 1) == 'Y')
                    && !StringAt(0, 6, "DANGER", "RANGER", "MANGER")
                    && !StringAt(current - 1, 1, "E", "I")
                    && !StringAt(current - 1, 3, "RGY", "OGY"))
                {
                    Add("K", "J");
                    return current + 2;
                }

                if (StringAt(current + 1, 1, "E", "I", "Y") || StringAt(current - 1, 4, "AGGI", "OGGI"))
                {
                    if ((StringAt(0, 4, "VAN ", "VON ") || StringAt(0, 3, "SCH")) || StringAt(current + 1, 2, "ET"))
                    {
                        Add("K");
                    }
                    else
                    {
                        if (StringAt(current + 1, 4, "IER ")) Add("J");
                        else Add("J", "K");
                    }
                    return current + 2;
                }

                int next = At(current + 1) == 'G' ? current + 2 : current + 1;
                Add("K");
                return next;
            }

            private int DoJ(int current, int last)
            {
                if (StringAt(current, 4, "JOSE") || StringAt(0, 4, "SAN "))
                {
                    if ((current == 0 && At(current + 4) == ' ') || StringAt(0, 4, "SAN "))
                        Add("H");
                    else
                        Add("J", "H");
                    return current + 1;
                }

                if (current == 0 && !StringAt(current, 4, "JOSE"))
                {
                    Add("J", "A");
                }
                else
                {
                    if (IsVowel(current - 1) && !SlavoGermanic() && (At(current + 1) == 'A' || At(current + 1) == 'O'))
                    {
                        Add("J", "H");
                    }
                    else
                    {
                        if (current == last)
                        {
                            Add("J", "");
                        }
                        else
                        {
                            if (!StringAt(current + 1, 1, "L", "T", "K", "S", "N", "M", "B", "Z")
                                && !StringAt(current - 1, 1, "S", "K", "L"))
                                Add("J");
                        }
                    }
                }

                if (At(current + 1) == 'J') return current + 2;
                return current + 1;
            }

            private int DoS(int current, int last)
            {
                if (StringAt(current - 1, 3, "ISL", "YSL")) return current + 1;

                if (current == 0 && StringAt(current, 5, "SUGAR"))
                {
                    Add("X", "S");
                    return current + 1;
                }

                if (StringAt(current, 2, "SH"))
                {
                    if (StringAt(current + 1, 4, "HEIM", "HOEK", "HOLM", "HOLZ")) Add("S");
                    else Add("X");
                    return current + 2;
                }

                if (StringAt(current, 3, "SIO", "SIA") || StringAt(current, 4, "SIAN"))
                {
                    if (!SlavoGermanic()) Add("S", "X");
                    else Add("S");
                    return current + 3;
                }

                if ((current == 0 && StringAt(current + 1, 1, "M", "N", "L", "W")) || StringAt(current + 1, 1, "Z"))
                {
                    Add("S", "X");
                    if (StringAt(current + 1, 1, "Z")) return current + 2;
                    return current + 1;
                }

                if (StringAt(current, 2, "SC"))
                {
                    if (At(current + 2) == 'H')
                    {
                        if (StringAt(current + 3, 2, "OO", "ER", "EN", "UY", "ED", "EM"))
                        {
                            if (StringAt(current + 3, 2, "ER", "EN")) Add("X", "SK");
                            else Add("SK");
                            return current + 3;
                        }
                        if (current == 0 && !IsVowel(3) && At(3) != 'W') Add("X", "S");
                        else Add("X");
                        return current + 3;
                    }

                    if (StringAt(current + 2, 1, "I", "E", "Y"))
                    {
                        Add("S");
                        return current + 3;
                    }
                    Add("SK");
                    return current + 3;
                }

                if (current == last && StringAt(current - 2, 2, "AI", "OI")) Add("", "S");
                else Add("S");

                if (StringAt(current + 1, 1, "S", "Z")) return current + 2;
                return current + 1;
            }

            private int DoW(int current, int last)
            {
                if (StringAt(current, 2, "WR"))
                {
                    Add("R");
                    return current + 2;
                }

                if (current == 0 && (IsVowel(current + 1) || StringAt(current, 2, "WH")))
                {
                    if (IsVowel(current + 1)) Add("A", "F");
                    else Add("A");
                }

                if ((current == last && IsVowel(current - 1))
                    || StringAt(current - 1, 5, "EWSKI", "EWSKY", "OWSKI", "OWSKY")
                    || StringAt(0, 3, "SCH"))
                {
                    Add("", "F");
                    return current + 1;
                }

                if (StringAt(current, 4, "WICZ", "WITZ"))
                {
                    Add("TS", "FX");
                    return current + 4;
                }

                return current + 1;
            }
        }

        #endregion
    }
}
