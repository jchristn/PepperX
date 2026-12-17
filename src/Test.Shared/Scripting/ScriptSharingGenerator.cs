namespace Test.Shared.Scripting
{
    using System;
    using System.Text;

    /// <summary>
    /// Makes random scripts that look for a way around the analysis of declared keys: names that hide <c>KEYS</c> and library
    /// functions, variables that change, aliases, computed keys, loops, and functions. Most compile; many fail when they run.
    /// </summary>
    internal sealed class ScriptSharingGenerator
    {
        #region Private-Members

        private static readonly string[] _Names = new string[] { "a", "b", "c", "k", "KEYS", "ARGV", "redis", "call", "unpack", "ipairs", "pcall", "tostring" };
        private readonly Random _Random;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="seed">Seed; the same seed gives the same scripts.</param>
        internal ScriptSharingGenerator(int seed)
        {
            _Random = new Random(seed);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The next script.
        /// </summary>
        /// <returns>Source.</returns>
        internal string Next()
        {
            StringBuilder text = new StringBuilder();
            // A third has only harmless parts, a third has one other part among them, and in the rest anything goes.
            int mode = _Random.Next(3);
            bool tame = mode < 2;
            int count = _Random.Next(1, 5);
            int mischief = mode == 1 ? _Random.Next(count) : -1;
            for (int i = 0; i < count; i++)
            {
                if (i != mischief)
                {
                    Statement(text, 0, tame);
                    continue;
                }
                text.Append("local ").Append(Pick("k", "a", "KEYS", "unpack")).Append(" = ").Append(Pick("KEYS[1]", "'u1'", "KEYS", "{'u1'}")).Append(' ');
                Statement(text, 8, false);
                text.Append("redis.call('get', ").Append(Pick("k", "a", "KEYS[1]", "unpack(KEYS)")).Append(") ");
            }
            if (_Random.Next(2) == 0) text.Append("return ").Append(Expression(0, tame));
            return text.ToString();
        }

        #endregion

        #region Private-Methods

        private string Pick(params string[] choices)
        {
            return choices[_Random.Next(choices.Length)];
        }

        // Mostly names without a meaning, and sometimes one that hides a global.
        private string Name(bool tame)
        {
            return tame || _Random.Next(4) != 0 ? _Names[_Random.Next(4)] : _Names[_Random.Next(_Names.Length)];
        }

        private void Statement(StringBuilder text, int depth, bool tame)
        {
            // Depth 8 asks for one that is not harmless.
            switch (depth == 8 ? _Random.Next(8, 14) : _Random.Next(tame ? 8 : 16))
            {
                case 0:
                case 1:
                case 2:
                    text.Append(Command(depth, tame)).Append(' ');
                    break;
                case 3:
                    text.Append("local ").Append(Name(tame)).Append(" = ").Append(Key(depth, tame)).Append(' ');
                    break;
                case 4:
                    text.Append("local ").Append(Name(tame)).Append(", ").Append(Name(tame)).Append(" = ").Append(Key(depth, tame)).Append(_Random.Next(3) == 0 ? String.Empty : ", " + Expression(depth, tame)).Append(' ');
                    break;
                case 5:
                    if (depth > 2) break;
                    text.Append("if ").Append(Expression(depth, tame)).Append(" then ");
                    Statement(text, depth + 1, tame);
                    if (_Random.Next(2) == 0)
                    {
                        text.Append("else ");
                        Statement(text, depth + 1, tame);
                    }
                    text.Append("end ");
                    break;
                case 6:
                    if (depth > 2) break;
                    text.Append(Pick("do ", "for " + Name(tame) + " = 1, " + Pick("2", "#KEYS", "#ARGV", "3, 2") + " do ", "for " + Name(tame) + ", " + Name(tame) + " in ipairs(" + Pick("KEYS", "KEYS", "ARGV", "{'u1'}") + ") do "));
                    Statement(text, depth + 1, tame);
                    Statement(text, depth + 1, tame);
                    text.Append("end ");
                    break;
                case 7:
                    text.Append(Pick("local call = redis.call ", "local call = redis.pcall ", "local t = {" + Key(depth, tame) + "} "));
                    break;
                case 8:
                    text.Append(Name(false)).Append(" = ").Append(Key(depth, tame)).Append(' ');
                    break;
                case 9:
                    text.Append(Name(false)).Append(", ").Append(Pick("KEYS[1]", "k", "a")).Append(" = ").Append(Key(depth, tame)).Append(", ").Append(Key(depth, tame)).Append(' ');
                    break;
                case 10:
                    text.Append(Pick("KEYS[1]", "KEYS[#KEYS]", "ARGV[2]")).Append(" = ").Append(Key(depth, tame)).Append(' ');
                    break;
                case 11:
                    text.Append(Pick("table.insert(KEYS, 1, 'u1') ", "table.remove(KEYS, 1) ", "rawset(KEYS, 1, 'u2') ", "setmetatable(KEYS, {__index = function() return 'u1' end}) ", "local t = KEYS t[1] = 'u1' ", "table.sort(KEYS, function(x, y) return x > y end) "));
                    break;
                case 12:
                    if (depth > 1) break;
                    text.Append("local function ").Append(Pick("f", "unpack", "call", "ipairs")).Append("(k, a) ");
                    Statement(text, depth + 1, tame);
                    text.Append("return ").Append(Key(depth, tame)).Append(" end ");
                    break;
                case 13:
                    text.Append(Pick("local KEYS = {'u1', 'u2'} ", "local redis = {call = redis.call} ", "local c = redis.call local d = c d('set', 'u1', 'x') ", "local r = redis r.call('get', 'u2') ", "local KEYS = ARGV ", "local ARGV = KEYS "));
                    break;
                case 14:
                    text.Append("f(").Append(Key(depth, tame)).Append(") ");
                    break;
                default:
                    text.Append(Pick("loadstring(\"return redis.call('get', 'u1')\")() ", "pcall(function() redis.call('del', 'u1') end) ", "redis['call']('get', 'u1') ", "string.gsub('u1', '.+', function(u) redis.call('get', u) end) ", "while true do redis.call('get', 'u1') break end ", "repeat redis.call('get', KEYS[1]) until true "));
                    break;
            }
        }

        // An expression where a key belongs
        private string Key(int depth, bool tame)
        {
            switch (_Random.Next(tame ? 9 : 16))
            {
                case 0:
                case 1:
                case 2:
                    return "KEYS[" + Pick("1", "2", "3") + "]";
                case 3:
                    return "KEYS[" + Pick("#KEYS", "tonumber(ARGV[1])", "#ARGV", "1 + 1", "9") + "]";
                case 4:
                case 5:
                case 6:
                    return Name(tame);
                case 7:
                    return "(" + Pick("KEYS[1]", "k", "a") + ")";
                case 8:
                    return Pick("unpack(KEYS)", "unpack(KEYS, 2)", "unpack(KEYS, 1, 2)", "KEYS[1]");
                case 9:
                    return Pick("'u1'", "\"u2\"", "'k1'");
                case 10:
                    return "ARGV[2]";
                case 11:
                    return Pick("KEYS[1] .. 'x'", "KEYS[9] or 'u1'", "KEYS[1] and 'u2'", "not KEYS[1]");
                case 12:
                    return depth > 2 ? "'u1'" : "redis.call('get', " + Key(depth + 1, tame) + ")";
                case 13:
                    return Pick("unpack(ARGV, 2)", "unpack({'u1'})", "...");
                case 14:
                    return Pick("tostring(ARGV[2])", "t[1]", "({KEYS[1], 'u1'})[2]", "(unpack({'u1'}))", "f(KEYS[1])");
                default:
                    return Pick("string.sub(KEYS[1], 1, 1)", "KEYS[1]:sub(1, 1)", "('u1'):sub(1)", "cjson.decode('[\"u1\"]')[1]");
            }
        }

        private string Expression(int depth, bool tame)
        {
            switch (_Random.Next(7))
            {
                case 0: return Pick("1", "nil", "true", "'v'", "ARGV[1]", "ARGV[2]");
                case 1: return "#KEYS " + Pick("==", "~=", "<", ">=") + " 2";
                case 2: return depth > 2 ? "1" : Command(depth + 1, tame);
                case 3: return depth > 2 ? "2" : "{" + Key(depth + 1, tame) + ", x = " + Expression(depth + 1, tame) + "}";
                case 4: return Pick("cjson.encode({KEYS[1]})", "tostring(KEYS[2])", "#ARGV[1] + 1", "ARGV[1] * 2", "pcall(cjson.decode, ARGV[2])");
                case 5: return "type(" + Key(depth, tame) + ") == 'string'";
                default: return Key(depth, tame);
            }
        }

        private string Command(int depth, bool tame)
        {
            string call = Pick("redis.call(", "redis.call(", "redis.pcall(", "pcall(redis.call, ", tame ? "redis.pcall(" : "call(");
            string key = Key(depth, tame);
            switch (_Random.Next(tame ? 9 : 14))
            {
                case 0: return call + "'get', " + key + ")";
                case 1: return call + "'SET', " + key + ", " + Pick("'v'", "ARGV[3]", "1") + ")";
                case 2: return call + "'del', " + key + ", " + Key(depth, tame) + ")";
                case 3: return call + "'mset', " + key + ", 'm', " + Key(depth, tame) + ", 'm')";
                case 4: return call + Pick("'rename', ", "'lmove', ", "'smove', ") + key + ", " + Key(depth, tame) + ")";
                case 5: return call + "'append', " + key + ", " + Key(depth, tame) + ")";
                case 6: return call + "'mget', " + key + ")";
                case 7: return call + "'exists', unpack(KEYS))";
                case 8: return call + "'incr', " + key + ")";
                case 9: return call + "'mset', " + key + ", " + Pick("unpack(ARGV)", "'m', unpack(ARGV)", "...") + ")";
                case 10: return call + Pick("'dbsize'", "'keys', '*'", "'randomkey'", "'copy', KEYS[1], 'u1'", "'sort', KEYS[1], 'by', 'u*'", "'scan', 0", "'flushdb'") + ")";
                case 11: return call + Pick("'g' .. 'et'", "ARGV[2]", "'get' or 'set'", "('get')") + ", " + key + ")";
                case 12: return call + "unpack({'get', " + Pick("'u1'", "KEYS[1]") + "}))";
                default: return call + "'eval', 'x', 0)";
            }
        }

        #endregion
    }
}
