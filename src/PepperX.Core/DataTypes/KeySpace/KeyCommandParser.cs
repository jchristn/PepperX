namespace PepperX.Core.DataTypes.KeySpace
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Parses the key and expiry commands into requests, with Redis's argument errors. Arity is checked by
    /// <see cref="DataTypeCommandParser"/> before these run. <c>OBJECT</c> and <c>MEMORY</c> are container
    /// commands; only <c>MEMORY USAGE</c> is a data-type subcommand (the rest of <c>MEMORY</c> is server-level).
    /// </summary>
    public static class KeyCommandParser
    {
        #region Public-Members

        /// <summary>
        /// The family's command table entries.
        /// </summary>
        public static IReadOnlyList<DataTypeCommandSpec> Specs { get; } = new List<DataTypeCommandSpec>
        {
            new DataTypeCommandSpec("DEL", -2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write, ParseDelete),
            new DataTypeCommandSpec("UNLINK", -2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseDelete),
            new DataTypeCommandSpec("EXISTS", -2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseExists),
            new DataTypeCommandSpec("TYPE", 2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseType),
            new DataTypeCommandSpec("KEYS", 2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.ContainerWide, ParseKeys),
            new DataTypeCommandSpec("SCAN", -2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.ContainerWide, ParseScan),
            new DataTypeCommandSpec("RENAME", 3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write, ParseRename),
            new DataTypeCommandSpec("RENAMENX", 3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseRename),
            new DataTypeCommandSpec("COPY", -3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom, ParseCopy),
            new DataTypeCommandSpec("MOVE", 3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseMove),
            new DataTypeCommandSpec("TOUCH", -2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseTouch),
            new DataTypeCommandSpec("RANDOMKEY", 1, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.ContainerWide, ParseRandom),
            new DataTypeCommandSpec("DBSIZE", 1, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast | DataTypeCommandFlagsEnum.ContainerWide, ParseCount),
            new DataTypeCommandSpec("FLUSHDB", -1, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.ContainerWide, ParseFlush),
            new DataTypeCommandSpec("FLUSHALL", -1, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.ContainerWide, ParseFlushAll),
            new DataTypeCommandSpec("OBJECT", -2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.None, ParseContainer, new List<DataTypeCommandSpec>
            {
                new DataTypeCommandSpec("OBJECT|ENCODING", 3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly, ParseObject),
                new DataTypeCommandSpec("OBJECT|FREQ", 3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly, ParseObject),
                new DataTypeCommandSpec("OBJECT|IDLETIME", 3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly, ParseObject),
                new DataTypeCommandSpec("OBJECT|REFCOUNT", 3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly, ParseObject),
                new DataTypeCommandSpec("OBJECT|HELP", 2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.NoEngine, ParseObjectHelp)
            }),
            new DataTypeCommandSpec("MEMORY", -2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.None, ParseContainer, new List<DataTypeCommandSpec>
            {
                new DataTypeCommandSpec("MEMORY|USAGE", -3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly, ParseMemoryUsage)
            }),
            new DataTypeCommandSpec("EXPIRE", -3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseExpire),
            new DataTypeCommandSpec("PEXPIRE", -3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseExpire),
            new DataTypeCommandSpec("EXPIREAT", -3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseExpire),
            new DataTypeCommandSpec("PEXPIREAT", -3, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParseExpire),
            new DataTypeCommandSpec("PERSIST", 2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.Fast, ParsePersist),
            new DataTypeCommandSpec("TTL", 2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseExpiry),
            new DataTypeCommandSpec("PTTL", 2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseExpiry),
            new DataTypeCommandSpec("EXPIRETIME", 2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseExpiry),
            new DataTypeCommandSpec("PEXPIRETIME", 2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.Fast, ParseExpiry),
            new DataTypeCommandSpec("SORT", -2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.Write | DataTypeCommandFlagsEnum.DenyOom | DataTypeCommandFlagsEnum.MovableKeys, ParseSort),
            new DataTypeCommandSpec("SORT_RO", -2, DataTypeFamilyEnum.Key, DataTypeCommandFlagsEnum.ReadOnly | DataTypeCommandFlagsEnum.MovableKeys, ParseSort)
        };

        #endregion

        #region Private-Members

        private static readonly IReadOnlyList<string> _ObjectHelp = new List<string>
        {
            "ENCODING <key>",
            "    Return the kind of internal representation used in order to store the value",
            "    associated with a <key>.",
            "FREQ <key>",
            "    Return the access frequency index of the <key>. The returned integer is",
            "    proportional to the logarithm of the recent access frequency of the key.",
            "IDLETIME <key>",
            "    Return the idle time of the <key>, that is the approximated number of",
            "    seconds elapsed since the last access to the key.",
            "REFCOUNT <key>",
            "    Return the number of references of the value associated with the specified",
            "    <key>."
        };

        private static string ExpireFlagsNx => "ERR NX and XX, GT or LT options at the same time are not compatible";
        private static string ExpireFlagsGtLt => "ERR GT and LT options at the same time are not compatible";
        private static string NoValuesOnlyHscan => "ERR NOVALUES option can only be used in HSCAN";

        #endregion

        #region Private-Methods

        private static DataTypeCommand ParseDelete(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeysRequest request = new KeysRequest { Keys = args.Keys(1, args.Count - 1) };
            return new DataTypeCommand<KeysRequest, CountResult>(spec, request,
                (e, c, r, t) => e.KeyDeleteAsync(c, r, t), KeyReplies.Count);
        }

        private static DataTypeCommand ParseExists(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeysRequest request = new KeysRequest { Keys = args.Keys(1, args.Count - 1) };
            return new DataTypeCommand<KeysRequest, CountResult>(spec, request,
                (e, c, r, t) => e.KeyExistsAsync(c, r, t), KeyReplies.Count);
        }

        private static DataTypeCommand ParseTouch(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeysRequest request = new KeysRequest { Keys = args.Keys(1, args.Count - 1) };
            return new DataTypeCommand<KeysRequest, CountResult>(spec, request,
                (e, c, r, t) => e.KeyTouchAsync(c, r, t), KeyReplies.Count);
        }

        private static DataTypeCommand ParseType(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, KeyTypeResult>(spec, request,
                (e, c, r, t) => e.KeyTypeAsync(c, r, t), KeyReplies.Type);
        }

        private static DataTypeCommand ParseKeys(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyPatternRequest request = new KeyPatternRequest { Pattern = args.Bytes(1) };
            return new DataTypeCommand<KeyPatternRequest, KeyListResult>(spec, request,
                (e, c, r, t) => e.KeyListAsync(c, r, t), KeyReplies.List);
        }

        private static DataTypeCommand ParseScan(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyScanRequest request = new KeyScanRequest { Cursor = args.Cursor(1) };
            for (int i = 2; i < args.Count; i += 2)
            {
                bool hasNext = i + 1 < args.Count;
                if (args.Is(i, "COUNT") && hasNext)
                {
                    long count = args.Long(i + 1);
                    if (count < 1) throw new CommandException(RedisErrors.Syntax);
                    request.Count = count;
                }
                else if (args.Is(i, "MATCH") && hasNext)
                {
                    ReadOnlySpan<byte> pattern = args.Span(i + 1);
                    request.Pattern = pattern.Length == 1 && pattern[0] == '*' ? null : args.Bytes(i + 1);
                }
                else if (args.Is(i, "TYPE") && hasNext)
                {
                    request.TypeName = args.Text(i + 1).ToLowerInvariant();
                }
                else if (args.Is(i, "NOVALUES"))
                {
                    throw new CommandException(NoValuesOnlyHscan);
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            return new DataTypeCommand<KeyScanRequest, KeyScanResult>(spec, request,
                (e, c, r, t) => e.KeyScanAsync(c, r, t), KeyReplies.Scan);
        }

        private static DataTypeCommand ParseRename(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool nx = spec.Name == "RENAMENX";
            KeyRenameRequest request = new KeyRenameRequest { Source = args.Key(1), Destination = args.Key(2), OnlyIfDestinationMissing = nx };
            if (nx)
            {
                return new DataTypeCommand<KeyRenameRequest, BooleanResult>(spec, request,
                    (e, c, r, t) => e.KeyRenameAsync(c, r, t), KeyReplies.RenameIfMissing);
            }
            return new DataTypeCommand<KeyRenameRequest, BooleanResult>(spec, request,
                (e, c, r, t) => e.KeyRenameAsync(c, r, t), KeyReplies.Rename);
        }

        private static DataTypeCommand ParseCopy(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyCopyRequest request = new KeyCopyRequest { Source = args.Key(1), Destination = args.Key(2) };
            for (int j = 3; j < args.Count; j++)
            {
                if (args.Is(j, "REPLACE"))
                {
                    request.Replace = true;
                }
                else if (args.Is(j, "DB") && j + 1 < args.Count)
                {
                    request.DestinationDatabase = DatabaseIndex(args, j + 1);
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            if (request.DestinationDatabase == null && String.Equals(request.Source, request.Destination, StringComparison.Ordinal))
            {
                throw new CommandException(RedisErrors.SameObject);
            }
            return new DataTypeCommand<KeyCopyRequest, BooleanResult>(spec, request,
                (e, c, r, t) => e.KeyCopyAsync(c, r, t), KeyReplies.Copy);
        }

        private static DataTypeCommand ParseMove(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyMoveRequest request = new KeyMoveRequest { Key = args.Key(1), DestinationDatabase = DatabaseIndex(args, 2) };
            return new DataTypeCommand<KeyMoveRequest, BooleanResult>(spec, request,
                (e, c, r, t) => e.KeyMoveAsync(c, r, t), KeyReplies.Move);
        }

        private static DataTypeCommand ParseRandom(CommandArguments args, DataTypeCommandSpec spec)
        {
            return new DataTypeCommand<EmptyRequest, KeyRandomResult>(spec, new EmptyRequest(),
                (e, c, r, t) => e.KeyRandomAsync(c, r, t), KeyReplies.Random);
        }

        private static DataTypeCommand ParseCount(CommandArguments args, DataTypeCommandSpec spec)
        {
            return new DataTypeCommand<EmptyRequest, CountResult>(spec, new EmptyRequest(),
                (e, c, r, t) => e.KeyCountAsync(c, r, t), KeyReplies.DatabaseSize);
        }

        private static DataTypeCommand ParseFlush(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyFlushRequest request = new KeyFlushRequest();
            if (args.Count == 2 && args.Is(1, "SYNC")) request.Mode = FlushModeEnum.Sync;
            else if (args.Count == 2 && args.Is(1, "ASYNC")) request.Mode = FlushModeEnum.Async;
            else if (args.Count != 1) throw new CommandException(RedisErrors.Syntax);
            return new DataTypeCommand<KeyFlushRequest, OkResult>(spec, request,
                (e, c, r, t) => e.KeyFlushAsync(c, r, t), KeyReplies.Flush);
        }

        private static DataTypeCommand ParseFlushAll(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyFlushRequest request = new KeyFlushRequest();
            if (args.Count == 2 && args.Is(1, "SYNC")) request.Mode = FlushModeEnum.Sync;
            else if (args.Count == 2 && args.Is(1, "ASYNC")) request.Mode = FlushModeEnum.Async;
            else if (args.Count != 1) throw new CommandException(RedisErrors.Syntax);
            return new DataTypeCommand<KeyFlushRequest, OkResult>(spec, request,
                (e, c, r, t) => e.KeyFlushAllAsync(c, r, t), KeyReplies.Flush);
        }

        private static DataTypeCommand ParseContainer(CommandArguments args, DataTypeCommandSpec spec)
        {
            return DataTypeCommandParser.ParseSubcommand(args, spec);
        }

        private static DataTypeCommand ParseObject(CommandArguments args, DataTypeCommandSpec spec)
        {
            ObjectInfoKindEnum kind = ObjectInfoKindEnum.Encoding;
            if (spec.Name == "OBJECT|FREQ") kind = ObjectInfoKindEnum.Frequency;
            else if (spec.Name == "OBJECT|IDLETIME") kind = ObjectInfoKindEnum.IdleTime;
            else if (spec.Name == "OBJECT|REFCOUNT") kind = ObjectInfoKindEnum.RefCount;
            KeyObjectRequest request = new KeyObjectRequest { Key = args.Key(2), Kind = kind };
            return new DataTypeCommand<KeyObjectRequest, KeyObjectResult>(spec, request,
                (e, c, r, t) => e.KeyObjectAsync(c, r, t), KeyReplies.Object);
        }

        private static DataTypeCommand ParseObjectHelp(CommandArguments args, DataTypeCommandSpec spec)
        {
            return DataTypeCommandParser.Constant(spec, DataTypeCommandParser.HelpReply("OBJECT", _ObjectHelp));
        }

        private static DataTypeCommand ParseMemoryUsage(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyMemoryUsageRequest request = new KeyMemoryUsageRequest { Key = args.Key(2) };
            for (int j = 3; j < args.Count; j++)
            {
                if (args.Is(j, "SAMPLES") && j + 1 < args.Count)
                {
                    long samples = args.Long(j + 1);
                    if (samples < 0) throw new CommandException(RedisErrors.Syntax);
                    request.Samples = samples;
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            return new DataTypeCommand<KeyMemoryUsageRequest, KeyMemoryUsageResult>(spec, request,
                (e, c, r, t) => e.KeyMemoryUsageAsync(c, r, t), KeyReplies.MemoryUsage);
        }

        private static DataTypeCommand ParseExpire(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool nx = false;
            bool xx = false;
            bool gt = false;
            bool lt = false;
            for (int j = 3; j < args.Count; j++)
            {
                if (args.Is(j, "NX")) nx = true;
                else if (args.Is(j, "XX")) xx = true;
                else if (args.Is(j, "GT")) gt = true;
                else if (args.Is(j, "LT")) lt = true;
                else throw new CommandException("ERR Unsupported option " + args.Text(j));
            }
            if (nx && (xx || gt || lt)) throw new CommandException(ExpireFlagsNx);
            if (gt && lt) throw new CommandException(ExpireFlagsGtLt);

            ExpirationKindEnum kind = ExpirationKindEnum.Seconds;
            if (spec.Name == "PEXPIRE") kind = ExpirationKindEnum.Milliseconds;
            else if (spec.Name == "EXPIREAT") kind = ExpirationKindEnum.UnixSeconds;
            else if (spec.Name == "PEXPIREAT") kind = ExpirationKindEnum.UnixMilliseconds;

            long when = args.Long(2);
            long ms = when;
            bool seconds = kind == ExpirationKindEnum.Seconds || kind == ExpirationKindEnum.UnixSeconds;
            if (seconds)
            {
                if (when > Int64.MaxValue / 1000 || when < Int64.MinValue / 1000) throw new CommandException(RedisErrors.InvalidExpireTime(spec.Name));
                ms = when * 1000;
            }
            if (kind == ExpirationKindEnum.Seconds || kind == ExpirationKindEnum.Milliseconds)
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (ms > Int64.MaxValue - now) throw new CommandException(RedisErrors.InvalidExpireTime(spec.Name));
            }

            ExpiryConditionEnum condition = ExpiryConditionEnum.Always;
            if (nx) condition = ExpiryConditionEnum.IfNoExpiry;
            else if (gt) condition = ExpiryConditionEnum.IfGreater;
            else if (lt) condition = ExpiryConditionEnum.IfLess;
            else if (xx) condition = ExpiryConditionEnum.IfHasExpiry;

            KeyExpireRequest request = new KeyExpireRequest
            {
                Key = args.Key(1),
                Expiration = new ExpirationSpec(kind, when),
                Condition = condition,
                RequireExistingExpiry = xx && (gt || lt)
            };
            return new DataTypeCommand<KeyExpireRequest, BooleanResult>(spec, request,
                (e, c, r, t) => e.KeyExpireAsync(c, r, t), KeyReplies.Expire);
        }

        private static DataTypeCommand ParsePersist(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            return new DataTypeCommand<KeyRequest, BooleanResult>(spec, request,
                (e, c, r, t) => e.KeyPersistAsync(c, r, t), KeyReplies.Persist);
        }

        private static DataTypeCommand ParseExpiry(CommandArguments args, DataTypeCommandSpec spec)
        {
            KeyRequest request = new KeyRequest { Key = args.Key(1) };
            Func<KeyRequest, KeyExpiryResult, ReplyProtocolEnum, CommandReply> reply = KeyReplies.TimeToLive;
            if (spec.Name == "PTTL") reply = KeyReplies.TimeToLiveMilliseconds;
            else if (spec.Name == "EXPIRETIME") reply = KeyReplies.ExpireTime;
            else if (spec.Name == "PEXPIRETIME") reply = KeyReplies.ExpireTimeMilliseconds;
            return new DataTypeCommand<KeyRequest, KeyExpiryResult>(spec, request,
                (e, c, r, t) => e.KeyExpiryAsync(c, r, t), reply);
        }

        private static DataTypeCommand ParseSort(CommandArguments args, DataTypeCommandSpec spec)
        {
            bool readOnly = spec.Name == "SORT_RO";
            KeySortRequest request = new KeySortRequest { Key = args.Key(1) };
            for (int j = 2; j < args.Count; j++)
            {
                int left = args.Count - j - 1;
                if (args.Is(j, "ASC"))
                {
                    request.Descending = false;
                }
                else if (args.Is(j, "DESC"))
                {
                    request.Descending = true;
                }
                else if (args.Is(j, "ALPHA"))
                {
                    request.Alpha = true;
                }
                else if (args.Is(j, "LIMIT") && left >= 2)
                {
                    request.Offset = args.Long(j + 1);
                    request.Count = args.Long(j + 2);
                    j += 2;
                }
                else if (!readOnly && args.Is(j, "STORE") && left >= 1)
                {
                    request.Destination = args.Key(j + 1);
                    j++;
                }
                else if (args.Is(j, "BY") && left >= 1)
                {
                    request.ByPattern = args.Bytes(j + 1);
                    j++;
                }
                else if (args.Is(j, "GET") && left >= 1)
                {
                    request.GetPatterns.Add(args.Bytes(j + 1));
                    j++;
                }
                else
                {
                    throw new CommandException(RedisErrors.Syntax);
                }
            }
            return new DataTypeCommand<KeySortRequest, KeySortResult>(spec, request,
                (e, c, r, t) => e.KeySortAsync(c, r, t), KeyReplies.Sort);
        }

        /// <summary>
        /// A database index (Redis <c>getIntFromObjectOrReply</c>, then <c>selectDb</c>'s lower bound; the upper
        /// bound depends on the server's databases and is the engine's to check).
        /// </summary>
        private static int DatabaseIndex(CommandArguments args, int index)
        {
            long value = args.Long(index);
            if (value < Int32.MinValue || value > Int32.MaxValue)
            {
                throw new CommandException("ERR value is out of range, value must between " + Int32.MinValue.ToString(CultureInfo.InvariantCulture) + " and " + Int32.MaxValue.ToString(CultureInfo.InvariantCulture));
            }
            if (value < 0) throw new CommandException(RedisErrors.DatabaseIndexOutOfRange);
            return (int)value;
        }

        #endregion
    }
}
