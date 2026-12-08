using System;
using System.Collections.Generic;
using System.Text;

namespace Spintax.Core
{
    /// <summary>
    /// Port of <c>internal/verbatim.ts</c> — the block constructs of author source, <c>/# … #/</c>
    /// comments and <c>/! … !/</c> verbatim spans (spintax-js#92, ADR 0001), and the span token
    /// codec.
    /// </summary>
    /// <remarks>
    /// <see cref="Project"/> is the one scan of author source, before anything else reads it:
    /// comments are removed, each span is replaced where it stands by a self-contained TOKEN that
    /// carries its content, and the reserved ranges are stripped from everything outside spans.
    /// Every later pass — directives, the tree, the validator, <c>Extract</c> — reads that
    /// projection, so none of them can see into a span, and the token rides along wherever text
    /// goes (a <c>#set</c> value, an <c>#include</c> body, the splice, a reused parse).
    /// <para>
    /// The token: U+F0000, then one pair of digits U+F1000+n per code point of the content
    /// (<c>c &gt;&gt; 12</c>, <c>c &amp; 0xFFF</c>), then U+F0001 — all in Supplementary Private
    /// Use Area-A, which no pass reads as a letter, a digit, whitespace, punctuation or markup. In
    /// UTF-16 every one of those is a SURROGATE PAIR, so everything here reads and writes code
    /// points by hand: the opener is U+DB80 U+DC00, the closer U+DB80 U+DC01, a digit a high
    /// surrogate in U+DB84–U+DB87 and any low one, and the whole reserved span range is a high
    /// surrogate in U+DB80–U+DB87 followed by a low one. A lone surrogate is not a code point of
    /// the range, as it is not under JavaScript's <c>u</c> flag. Constants are integers on
    /// purpose: an escape written into this file can be resolved in transit (AGENTS.md).
    /// </para>
    /// <para>
    /// Every pass is a scanner, none a regex: a span of 100 000 characters is one token of
    /// 400 004 UTF-16 units, and a repeated group over it is what broke the PHP engines' PCRE
    /// stack (fixed in spintax/core 0.14.2).
    /// </para>
    /// </remarks>
    internal static class Verbatim
    {
        private const int OpenCp = 0xF0000;
        private const int CloseCp = 0xF0001;
        private const int DigitCp = 0xF1000;

        private const char SpanHigh = (char)0xDB80;    // high surrogate of the opener and the closer
        private const char OpenLow = (char)0xDC00;
        private const char CloseLow = (char)0xDC01;
        private const char DigitHighFirst = (char)0xDB84;
        private const char RangeHighLast = (char)0xDB87; // U+F1FFF, the end of the span range

        private const char SentinelFirst = (char)0xE000;
        private const char SentinelLast = (char)0xE005;

        /// <summary>Encode a span's content as a token, one digit pair per code point.</summary>
        public static string Encode(string content)
        {
            var sb = new StringBuilder(content.Length * 4 + 4);
            AppendCodePoint(sb, OpenCp);
            for (var i = 0; i < content.Length; i++)
            {
                int c = content[i];
                // A well-formed pair is one code point; a lone surrogate is its own code point,
                // as `for (const ch of content)` reads it.
                if (char.IsHighSurrogate(content[i]) && i + 1 < content.Length && char.IsLowSurrogate(content[i + 1]))
                {
                    c = char.ConvertToUtf32(content[i], content[i + 1]);
                    i++;
                }
                AppendCodePoint(sb, DigitCp + (c >> 12));
                AppendCodePoint(sb, DigitCp + (c & 0xFFF));
            }
            AppendCodePoint(sb, CloseCp);
            return sb.ToString();
        }

        /// <summary>
        /// Replace every well-formed token by its content — one left-to-right pass that never
        /// re-reads what it emitted, so a span whose content is itself a token decodes once.
        /// Anything malformed is left as it is.
        /// </summary>
        public static string Decode(string text)
        {
            if (!HasSpanHigh(text)) return text;
            StringBuilder? sb = null;
            var emitted = 0;
            var i = 0;
            while ((i = text.IndexOf(SpanHigh, i)) >= 0)
            {
                if (!IsOpenAt(text, i))
                {
                    i++;
                    continue;
                }
                var end = TokenEnd(text, i, out var runEnd);
                if (end < 0)
                {
                    i = runEnd;
                    continue;
                }
                sb ??= new StringBuilder(text.Length);
                sb.Append(text, emitted, i - emitted);
                for (var j = i + 2; j < end - 2; j += 4)
                {
                    var cp = (DigitAt(text, j) << 12) | DigitAt(text, j + 2);
                    if (cp <= 0xFFFF) sb.Append((char)cp); // a lone surrogate comes back as itself
                    else AppendCodePoint(sb, cp);
                }
                emitted = i = end;
            }
            return sb is null ? text : sb.Append(text, emitted, text.Length - emitted).ToString();
        }

        /// <summary>
        /// What a value costs the expansion budget, and what it measures in <c>MaxLength</c>: its
        /// length with every token counted as its decoded content (ADR 0001 rule 7a), so the
        /// encoding does not move the point where a bounded expansion stops. Counts; allocates
        /// nothing.
        /// </summary>
        public static int DecodedLength(string value)
        {
            if (!HasSpanHigh(value)) return value.Length;
            var length = value.Length;
            var i = 0;
            while ((i = value.IndexOf(SpanHigh, i)) >= 0)
            {
                if (!IsOpenAt(value, i))
                {
                    i++;
                    continue;
                }
                var end = TokenEnd(value, i, out var runEnd);
                if (end < 0)
                {
                    i = runEnd;
                    continue;
                }
                var content = 0;
                for (var j = i + 2; j < end - 2; j += 4)
                    content += ((DigitAt(value, j) << 12) | DigitAt(value, j + 2)) > 0xFFFF ? 2 : 1;
                length -= (end - i) - content;
                i = end;
            }
            return length;
        }

        /// <summary>
        /// Strip the span range from a runtime value, so data cannot carry a ready-made token past
        /// the template's sanitising (ADR 0001 rule 4). The neutralize sentinels stay: those are
        /// how a host shields a value. A null value passes through as it is: a host's map may hold
        /// one, and an unreferenced null rendered before this strip existed.
        /// </summary>
        public static string StripSpanRange(string value)
        {
            if (value is null || !HasSpanHigh(value)) return value!;
            StringBuilder? sb = null;
            var emitted = 0;
            for (var i = 0; i < value.Length; i++)
            {
                if (!IsRangePairAt(value, i, value.Length)) continue;
                sb ??= new StringBuilder(value.Length);
                sb.Append(value, emitted, i - emitted);
                emitted = i + 2;
                i++;
            }
            return sb is null ? value : sb.Append(value, emitted, value.Length - emitted).ToString();
        }

        /// <summary>
        /// Scan author source once, left to right: the next <c>/#</c> or <c>/!</c>, whichever
        /// comes first, runs to the first matching closer searched from the END of the opener, so
        /// <c>/!/</c> does not close itself. A comment is removed; a span is encoded, an empty one
        /// removed. An opener with no closer is two characters of text and the scan goes on after
        /// it — the reading of the alternation <c>/#[\s\S]*?#/|/![\s\S]*?!/</c> (no nesting;
        /// whichever opener comes first wins).
        /// </summary>
        /// <remarks>
        /// Linear: once a closer is missing from some offset on, it is missing from every later
        /// one, so each kind's opener and closer are searched for at most once past any point. The
        /// searches are ordinal — the default string search is culture-sensitive.
        /// </remarks>
        public static Projection Project(string src)
        {
            var p = new Projection(src);

            var from = 0; // first source offset not yet emitted
            var at = 0; // where the next opener is searched from
            var nextComment = -2;
            var nextSpan = -2;
            var commentCloserGone = false;
            var spanCloserGone = false;
            for (; ; )
            {
                if (nextComment != -1 && nextComment < at) nextComment = src.IndexOf("/#", at, StringComparison.Ordinal);
                if (nextSpan != -1 && nextSpan < at) nextSpan = src.IndexOf("/!", at, StringComparison.Ordinal);
                if (nextComment == -1 && nextSpan == -1) break;
                var isSpan = nextComment == -1 || (nextSpan != -1 && nextSpan < nextComment);
                var open = isSpan ? nextSpan : nextComment;
                var gone = isSpan ? spanCloserGone : commentCloserGone;
                var close = gone ? -1 : src.IndexOf(isSpan ? "!/" : "#/", open + 2, StringComparison.Ordinal);
                if (close == -1)
                {
                    if (isSpan)
                    {
                        spanCloserGone = true;
                        if (p.Unclosed == -1) p.Unclosed = open;
                    }
                    else
                    {
                        commentCloserGone = true;
                    }
                    at = open + 2;
                    continue;
                }
                p.Copy(from, open);
                if (isSpan)
                {
                    p.Spans++;
                    if (close > open + 2) p.Push(open, close + 2, Encode(src.Substring(open + 2, close - open - 2)), token: true);
                }
                from = at = close + 2;
            }
            p.Copy(from, src.Length);
            p.Seal();
            return p;
        }

        // ── the code-point reads ─────────────────────────────────────────────────────────

        /// <summary>Any high surrogate of the span range: a text without one holds no token.</summary>
        private static bool HasSpanHigh(string s)
        {
            foreach (var ch in s)
                if (ch >= SpanHigh && ch <= RangeHighLast) return true;
            return false;
        }

        private static bool IsOpenAt(string s, int i) => i + 1 < s.Length && s[i] == SpanHigh && s[i + 1] == OpenLow;

        private static bool IsCloseAt(string s, int i) => i + 1 < s.Length && s[i] == SpanHigh && s[i + 1] == CloseLow;

        /// <summary>The digit value 0..4095 of the pair at <paramref name="i"/>, or -1.</summary>
        private static int DigitAt(string s, int i)
        {
            if (i + 1 >= s.Length) return -1;
            var hi = s[i];
            var lo = s[i + 1];
            if (hi < DigitHighFirst || hi > RangeHighLast || !char.IsLowSurrogate(lo)) return -1;
            return char.ConvertToUtf32(hi, lo) - DigitCp;
        }

        /// <summary>
        /// The exclusive end of the well-formed token opening at <paramref name="i"/> (an even run
        /// of digits, then the closer, every pair a valid code point), or -1. <paramref name="runEnd"/>
        /// is where the digit run stops: no token can start inside it, so a failed scan resumes there.
        /// </summary>
        private static int TokenEnd(string s, int i, out int runEnd)
        {
            var j = i + 2;
            var count = 0;
            var valid = true;
            while (DigitAt(s, j) >= 0)
            {
                // An odd digit is the high half of a code point; one above U+10FFFF cannot be
                // written back. Only Encode mints a token and it cannot make one, so this is a
                // guard, not a case: the token is then left as it is.
                if ((count & 1) == 1 && ((DigitAt(s, j - 2) << 12) | DigitAt(s, j)) > 0x10FFFF) valid = false;
                j += 2;
                count++;
            }
            runEnd = j;
            return valid && (count & 1) == 0 && IsCloseAt(s, j) ? j + 2 : -1;
        }

        /// <summary>A code point of the span range (a high U+DB80–U+DB87, then a low surrogate) at <paramref name="i"/>, before <paramref name="end"/>.</summary>
        private static bool IsRangePairAt(string s, int i, int end) =>
            i + 1 < end && s[i] >= SpanHigh && s[i] <= RangeHighLast && char.IsLowSurrogate(s[i + 1]);

        private static bool IsSentinel(char ch) => ch >= SentinelFirst && ch <= SentinelLast;

        private static void AppendCodePoint(StringBuilder sb, int cp)
        {
            if (cp < 0x10000)
            {
                sb.Append((char)cp);
                return;
            }
            var v = cp - 0x10000;
            sb.Append((char)(0xD800 + (v >> 10))).Append((char)(0xDC00 + (v & 0x3FF)));
        }

        /// <summary>
        /// The scan of author source: the projection every later pass reads, and the segment map
        /// back to the source (ADR 0001 rule 9).
        /// </summary>
        internal sealed class Projection
        {
            private readonly string _src;
            private readonly StringBuilder _out = new StringBuilder();
            // Segments of the projection, in order: where each starts in the projection, the
            // source range it stands for, and whether it is a token (whose length differs from
            // its source, so it cannot be mapped by offset arithmetic).
            private readonly List<int> _outStarts = new List<int>();
            private readonly List<int> _srcStarts = new List<int>();
            private readonly List<int> _srcEnds = new List<int>();
            private readonly List<bool> _tokens = new List<bool>();

            internal Projection(string src)
            {
                _src = src;
                Text = src;
            }

            /// <summary>Comments removed, spans encoded, reserved ranges stripped outside spans.</summary>
            public string Text { get; private set; }

            /// <summary>Spans found, the empty <c>/!!/</c> included.</summary>
            public int Spans { get; internal set; }

            /// <summary>Source offset of the first <c>/!</c> with no closer after it, or -1.</summary>
            public int Unclosed { get; internal set; } = -1;

            /// <summary>Copy source text outside any block construct, without the reserved code points.</summary>
            internal void Copy(int start, int end)
            {
                var from = start;
                for (var i = start; i < end; i++)
                {
                    int skip;
                    if (IsSentinel(_src[i])) skip = 1;
                    else if (IsRangePairAt(_src, i, end)) skip = 2;
                    else continue;
                    if (i > from) Push(from, i, null, token: false);
                    from = i + skip;
                    i += skip - 1;
                }
                if (from < end) Push(from, end, null, token: false);
            }

            internal void Push(int srcStart, int srcEnd, string? piece, bool token)
            {
                _outStarts.Add(_out.Length);
                _srcStarts.Add(srcStart);
                _srcEnds.Add(srcEnd);
                _tokens.Add(token);
                if (piece is null) _out.Append(_src, srcStart, srcEnd - srcStart);
                else _out.Append(piece);
            }

            internal void Seal()
            {
                // The common case — no comment, no span, nothing reserved — keeps the source string itself.
                var identity = _tokens.Count == 1 && !_tokens[0] && _srcStarts[0] == 0 && _srcEnds[0] == _src.Length;
                Text = identity || _src.Length == 0 && _tokens.Count == 0 ? _src : _out.ToString();
            }

            /// <summary>Whether the projection is the source itself, so positions need no mapping.</summary>
            public bool IsIdentity => ReferenceEquals(Text, _src);

            /// <summary>The last segment starting at or before <paramref name="offset"/>, or -1.</summary>
            private int SegmentAt(int offset)
            {
                var hi = _outStarts.Count - 1;
                if (hi < 0 || _outStarts[0] > offset) return -1;
                var lo = 0;
                while (lo < hi)
                {
                    var mid = (lo + hi + 1) >> 1;
                    if (_outStarts[mid] <= offset) lo = mid;
                    else hi = mid - 1;
                }
                return lo;
            }

            /// <summary>Maps an offset in <see cref="Text"/> back to an offset in the source.</summary>
            public int ToSource(int offset)
            {
                var at = SegmentAt(offset);
                if (at == -1) return 0;
                var delta = offset - _outStarts[at];
                if (delta <= 0) return _srcStarts[at];
                if (_tokens[at]) return _srcEnds[at];
                return Math.Min(_srcStarts[at] + delta, _srcEnds[at]);
            }

            /// <summary>
            /// Maps an EXCLUSIVE end offset back: biased to the left, so a range that ends just
            /// before removed text (a comment, an empty span, a stripped character) does not
            /// stretch over it.
            /// </summary>
            public int ToSourceEnd(int offset)
            {
                if (offset <= 0) return ToSource(0);
                var at = SegmentAt(offset - 1);
                if (at == -1) return 0;
                if (_tokens[at]) return _srcEnds[at];
                return Math.Min(_srcStarts[at] + (offset - _outStarts[at]), _srcEnds[at]);
            }
        }
    }
}
