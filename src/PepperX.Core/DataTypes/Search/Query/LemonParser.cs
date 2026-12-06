namespace PepperX.Core.DataTypes.Search.Query
{
    using System;

    /// <summary>
    /// A port of the Lemon LALR(1) driver (<c>yy_find_shift_action</c>, <c>yy_find_reduce_action</c>, <c>yy_shift</c>,
    /// <c>yy_reduce</c>, and the parse loop without an error symbol) over RediSearch's generated tables. The grammar
    /// supplies the reduce actions, the stack overflow handler, and the syntax error handler.
    /// </summary>
    internal abstract class LemonParser
    {
        #region Internal-Members

        /// <summary>
        /// The parse state.
        /// </summary>
        internal QueryParseState State;

        #endregion

        #region Private-Members

        private readonly int[] _Action;
        private readonly int[] _Lookahead;
        private readonly int[] _ShiftOffset;
        private readonly int[] _ReduceOffset;
        private readonly int[] _Default;
        private readonly int[] _RuleLhs;
        private readonly int[] _RuleNRhs;
        private readonly int[] _Fallback;
        private readonly int _MaxShift;
        private readonly int _MinShiftReduce;
        private readonly int _MaxShiftReduce;
        private readonly int _ErrorAction;
        private readonly int _AcceptAction;
        private readonly int _MinReduce;
        private readonly int _StackDepth;

        private readonly int[] _StateNo;
        private readonly int[] _Major;
        private readonly object?[] _Minor;
        private int _Top = 0;
        private int _ErrCnt = -1;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a table set.
        /// </summary>
        protected LemonParser(
            QueryParseState state,
            int[] action, int[] lookahead, int[] shiftOffset, int[] reduceOffset, int[] defaults,
            int[] ruleLhs, int[] ruleNRhs, int[] fallback,
            int maxShift, int minShiftReduce, int maxShiftReduce, int errorAction, int acceptAction, int minReduce,
            int stackDepth)
        {
            State = state;
            _Action = action;
            _Lookahead = lookahead;
            _ShiftOffset = shiftOffset;
            _ReduceOffset = reduceOffset;
            _Default = defaults;
            _RuleLhs = ruleLhs;
            _RuleNRhs = ruleNRhs;
            _Fallback = fallback;
            _MaxShift = maxShift;
            _MinShiftReduce = minShiftReduce;
            _MaxShiftReduce = maxShiftReduce;
            _ErrorAction = errorAction;
            _AcceptAction = acceptAction;
            _MinReduce = minReduce;
            _StackDepth = stackDepth;
            _StateNo = new int[stackDepth];
            _Major = new int[stackDepth];
            _Minor = new object?[stackDepth];
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Feed one token (major 0 is the end of input).
        /// </summary>
        /// <param name="major">Token code.</param>
        /// <param name="minor">Token value (a copy is kept).</param>
        internal void Parse(int major, QueryToken minor)
        {
            bool endOfInput = major == 0;
            int act = _StateNo[_Top];
            while (true)
            {
                act = FindShiftAction(major, act);
                if (act >= _MinReduce)
                {
                    int rule = act - _MinReduce;
                    if (_RuleNRhs[rule] == 0 && _Top >= _StackDepth - 1)
                    {
                        StackOverflow();
                        break;
                    }
                    act = DoReduce(rule, minor);
                }
                else if (act <= _MaxShiftReduce)
                {
                    Shift(act, major, minor.Copy());
                    _ErrCnt--;
                    break;
                }
                else if (act == _AcceptAction)
                {
                    _Top--;
                    return;
                }
                else
                {
                    if (_ErrCnt <= 0) SyntaxError(major, minor);
                    _ErrCnt = 3;
                    if (endOfInput)
                    {
                        _Top = 0;
                        _ErrCnt = -1;
                    }
                    break;
                }
            }
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// The value of the right-hand-side symbol at an offset from the top (0 is the last symbol, -1 the one before).
        /// </summary>
        /// <param name="offset">Offset (0 or negative).</param>
        /// <returns>Value.</returns>
        protected object? At(int offset)
        {
            return _Minor[_Top + offset];
        }

        /// <summary>
        /// The token at an offset from the top.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <returns>Token (a placeholder when absent).</returns>
        protected QueryToken Tok(int offset)
        {
            QueryToken? t = _Minor[_Top + offset] as QueryToken;
            return t ?? new QueryToken();
        }

        /// <summary>
        /// The node at an offset from the top.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <returns>Node or null.</returns>
        protected QueryNode? Node(int offset)
        {
            return _Minor[_Top + offset] as QueryNode;
        }

        /// <summary>
        /// Run the reduce action of a rule and return the left-hand-side value.
        /// </summary>
        /// <param name="rule">Rule number.</param>
        /// <param name="lookahead">Lookahead token.</param>
        /// <returns>Value.</returns>
        protected abstract object? Reduce(int rule, QueryToken lookahead);

        /// <summary>
        /// The <c>%stack_overflow</c> code.
        /// </summary>
        protected abstract void OnStackOverflow();

        /// <summary>
        /// The <c>%syntax_error</c> code.
        /// </summary>
        /// <param name="major">Token code.</param>
        /// <param name="token">Token.</param>
        protected abstract void OnSyntaxError(int major, QueryToken token);

        #endregion

        #region Private-Methods

        private int FindShiftAction(int lookahead, int stateNo)
        {
            if (stateNo > _MaxShift) return stateNo;
            while (true)
            {
                int i = _ShiftOffset[stateNo] + lookahead;
                if (i < 0 || i >= _Lookahead.Length || _Lookahead[i] != lookahead)
                {
                    if (lookahead < _Fallback.Length)
                    {
                        int fallback = _Fallback[lookahead];
                        if (fallback != 0)
                        {
                            lookahead = fallback;
                            continue;
                        }
                    }
                    return _Default[stateNo];
                }
                return _Action[i];
            }
        }

        private int FindReduceAction(int stateNo, int lookahead)
        {
            int i = _ReduceOffset[stateNo] + lookahead;
            return _Action[i];
        }

        private void Shift(int newState, int major, object? minor)
        {
            _Top++;
            if (_Top > _StackDepth - 1)
            {
                _Top--;
                StackOverflow();
                return;
            }
            if (newState > _MaxShift) newState += _MinReduce - _MinShiftReduce;
            _StateNo[_Top] = newState;
            _Major[_Top] = major;
            _Minor[_Top] = minor;
        }

        private int DoReduce(int rule, QueryToken lookahead)
        {
            object? value = Reduce(rule, lookahead);
            int lhs = _RuleLhs[rule];
            int size = _RuleNRhs[rule];
            int act = FindReduceAction(_StateNo[_Top + size], lhs);
            _Top += size + 1;
            _StateNo[_Top] = act;
            _Major[_Top] = lhs;
            _Minor[_Top] = value;
            return act;
        }

        private void StackOverflow()
        {
            _Top = 0;
            OnStackOverflow();
        }

        private void SyntaxError(int major, QueryToken token)
        {
            OnSyntaxError(major, token);
        }

        #endregion
    }
}
