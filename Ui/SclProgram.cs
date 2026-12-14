using System;
using System.Collections.Generic;
using System.Globalization;

namespace TiaOpennessController.Ui
{
    internal enum SclValueKind
    {
        Unknown,
        Bool,
        Int,
        Real,
        Time
    }

    /// <summary>一个声明出来的变量(VAR_INPUT / VAR_OUTPUT / VAR / VAR_TEMP ...)。</summary>
    internal sealed class SclVarDecl
    {
        public string Name { get; set; }
        public string TypeName { get; set; }

        /// <summary>Input / Output / InOut / Static / Temp / Constant</summary>
        public string Section { get; set; }

        public SclValueKind Kind { get; set; }
        public bool HasInit { get; set; }
        public double InitNumber { get; set; }
        public bool InitBool { get; set; }

        /// <summary>TON / TOF / TP / R_TRIG / F_TRIG 需要在演练里按实例维护状态(TIA 的定时器类型名带 _TIME)。</summary>
        public bool IsTimerOrEdge
        {
            get
            {
                string type = (TypeName ?? string.Empty).Replace("\"", string.Empty).Trim().ToUpperInvariant();
                return type == "TON" || type == "TON_TIME" || type == "TOF" || type == "TOF_TIME"
                       || type == "TP" || type == "TP_TIME" || type == "R_TRIG" || type == "F_TRIG";
            }
        }
    }

    internal sealed class SclDeclarations
    {
        public string BlockType { get; set; }
        public string BlockName { get; set; }
        public List<SclVarDecl> Vars { get; } = new List<SclVarDecl>();

        public bool IsFunctionBlock
        {
            get { return string.Equals(BlockType, "FUNCTION_BLOCK", StringComparison.OrdinalIgnoreCase); }
        }

        public bool IsFunction
        {
            get { return string.Equals(BlockType, "FUNCTION", StringComparison.OrdinalIgnoreCase); }
        }

        public SclVarDecl Find(string name)
        {
            foreach (SclVarDecl v in Vars)
            {
                if (string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return v;
                }
            }

            return null;
        }

        public List<SclVarDecl> InSection(string section)
        {
            List<SclVarDecl> list = new List<SclVarDecl>();
            foreach (SclVarDecl v in Vars)
            {
                if (string.Equals(v.Section, section, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(v);
                }
            }

            return list;
        }
    }

    internal sealed class SclParseException : Exception
    {
        public int Line { get; }

        public SclParseException(int line, string message) : base(message)
        {
            Line = line;
        }
    }

    // ---------------------------------------------------------------- 词法

    internal enum SclTokenKind
    {
        Ident,
        Number,
        Time,
        Symbol,
        Keyword,
        End
    }

    internal sealed class SclToken
    {
        public SclTokenKind Kind;
        public string Text = string.Empty;
        public int Line;
        public double Number;
        public long TimeMs;

        public override string ToString()
        {
            return Text;
        }
    }

    internal static class SclLexer
    {
        private static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "IF", "THEN", "ELSIF", "ELSE", "END_IF",
            "CASE", "OF", "END_CASE",
            "FOR", "TO", "BY", "DO", "END_FOR",
            "WHILE", "END_WHILE", "REPEAT", "UNTIL", "END_REPEAT",
            "RETURN", "EXIT", "CONTINUE", "GOTO",
            "AND", "OR", "XOR", "NOT", "MOD",
            "TRUE", "FALSE",
            "BEGIN", "END", "REGION", "END_REGION",
            "FUNCTION_BLOCK", "END_FUNCTION_BLOCK", "FUNCTION", "END_FUNCTION",
            "ORGANIZATION_BLOCK", "END_ORGANIZATION_BLOCK",
            "DATA_BLOCK", "END_DATA_BLOCK", "TYPE", "END_TYPE",
            "VAR_INPUT", "VAR_OUTPUT", "VAR_IN_OUT", "VAR_TEMP", "VAR_CONSTANT", "VAR",
            "END_VAR", "RETAIN", "NON_RETAIN",
            "ARRAY", "STRUCT", "END_STRUCT", "AT"
        };

        public static List<SclToken> Tokenize(string code)
        {
            List<SclToken> tokens = new List<SclToken>();
            int i = 0;
            int line = 1;
            int n = code.Length;

            while (i < n)
            {
                char c = code[i];

                if (c == '\n')
                {
                    line++;
                    i++;
                    continue;
                }

                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }

                if (c == '/' && i + 1 < n && code[i + 1] == '/')
                {
                    while (i < n && code[i] != '\n')
                    {
                        i++;
                    }
                    continue;
                }

                if (c == '(' && i + 1 < n && code[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < n && !(code[i] == '*' && code[i + 1] == ')'))
                    {
                        if (code[i] == '\n')
                        {
                            line++;
                        }
                        i++;
                    }
                    i = Math.Min(n, i + 2);
                    continue;
                }

                if (c == '/' && i + 1 < n && code[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < n && !(code[i] == '*' && code[i + 1] == '/'))
                    {
                        if (code[i] == '\n')
                        {
                            line++;
                        }
                        i++;
                    }
                    i = Math.Min(n, i + 2);
                    continue;
                }

                if (c == '"')
                {
                    int start = i + 1;
                    i++;
                    while (i < n && code[i] != '"' && code[i] != '\n')
                    {
                        i++;
                    }
                    SclToken t = new SclToken { Kind = SclTokenKind.Ident, Line = line };
                    t.Text = code.Substring(start, Math.Max(0, i - start));
                    tokens.Add(t);
                    if (i < n && code[i] == '"')
                    {
                        i++;
                    }
                    continue;
                }

                if (c == '\'')
                {
                    i++;
                    while (i < n && code[i] != '\'' && code[i] != '\n')
                    {
                        i++;
                    }
                    if (i < n && code[i] == '\'')
                    {
                        i++;
                    }
                    tokens.Add(new SclToken { Kind = SclTokenKind.Ident, Text = string.Empty, Line = line });
                    continue;
                }

                if (char.IsDigit(c))
                {
                    int start = i;
                    while (i < n && (char.IsDigit(code[i]) || code[i] == '.'))
                    {
                        i++;
                    }
                    if (i < n && (code[i] == 'e' || code[i] == 'E'))
                    {
                        i++;
                        if (i < n && (code[i] == '+' || code[i] == '-'))
                        {
                            i++;
                        }
                        while (i < n && char.IsDigit(code[i]))
                        {
                            i++;
                        }
                    }

                    string text = code.Substring(start, i - start);
                    double value = 0;
                    try
                    {
                        value = double.Parse(text, CultureInfo.InvariantCulture);
                    }
                    catch (Exception)
                    {
                    }
                    tokens.Add(new SclToken
                    {
                        Kind = SclTokenKind.Number,
                        Text = text,
                        Line = line,
                        Number = value,
                        TimeMs = (long)value
                    });
                    continue;
                }

                if (IsIdentStart(c))
                {
                    int start = i;
                    while (i < n && IsIdentPart(code[i]))
                    {
                        i++;
                    }

                    string text = code.Substring(start, i - start);

                    // 时间字面量:T#5S / TIME#1M30S
                    if (i < n && code[i] == '#' && IsTimePrefix(text))
                    {
                        i++;
                        int vstart = i;
                        while (i < n && (char.IsDigit(code[i]) || code[i] == '.' || char.IsLetter(code[i])))
                        {
                            i++;
                        }
                        string raw = code.Substring(vstart, i - vstart);
                        tokens.Add(new SclToken
                        {
                            Kind = SclTokenKind.Time,
                            Text = text + "#" + raw,
                            Line = line,
                            TimeMs = ParseTime(raw)
                        });
                        continue;
                    }

                    SclToken t = new SclToken { Line = line, Text = text };
                    t.Kind = Keywords.Contains(text) ? SclTokenKind.Keyword : SclTokenKind.Ident;
                    t.Number = 0;
                    tokens.Add(t);
                    continue;
                }

                string two = i + 1 < n ? code.Substring(i, 2) : string.Empty;
                if (two == ":=" || two == "=>" || two == "<=" || two == ">=" || two == "<>" || two == "..")
                {
                    tokens.Add(new SclToken { Kind = SclTokenKind.Symbol, Text = two, Line = line });
                    i += 2;
                    continue;
                }

                tokens.Add(new SclToken { Kind = SclTokenKind.Symbol, Text = c.ToString(), Line = line });
                i++;
            }

            tokens.Add(new SclToken { Kind = SclTokenKind.End, Text = string.Empty, Line = line });
            return tokens;
        }

        private static bool IsTimePrefix(string text)
        {
            string t = text.ToUpperInvariant();
            return t == "T" || t == "TIME" || t == "LTIME" || t == "S5T" || t == "S5TIME";
        }

        private static long ParseTime(string raw)
        {
            long total = 0;
            int i = 0;
            while (i < raw.Length)
            {
                int start = i;
                while (i < raw.Length && (char.IsDigit(raw[i]) || raw[i] == '.'))
                {
                    i++;
                }
                if (start == i)
                {
                    break;
                }

                double value;
                try
                {
                    value = double.Parse(raw.Substring(start, i - start), CultureInfo.InvariantCulture);
                }
                catch (Exception)
                {
                    value = 0;
                }

                int unitStart = i;
                while (i < raw.Length && char.IsLetter(raw[i]))
                {
                    i++;
                }
                string unit = raw.Substring(unitStart, i - unitStart).ToLowerInvariant();

                long factor;
                switch (unit)
                {
                    case "ms": factor = 1; break;
                    case "s": factor = 1000; break;
                    case "m": factor = 60 * 1000; break;
                    case "h": factor = 60 * 60 * 1000; break;
                    case "d": factor = 24 * 60 * 60 * 1000; break;
                    default: factor = 1000; break;
                }

                total += (long)(value * factor);
            }

            return total;
        }

        private static bool IsIdentStart(char c)
        {
            return char.IsLetter(c) || c == '_' || c >= 128;
        }

        private static bool IsIdentPart(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c >= 128;
        }
    }

    // ---------------------------------------------------------------- 语法树

    internal abstract class SclStmt
    {
        public int Line;
    }

    internal sealed class SclEmptyStmt : SclStmt
    {
    }

    internal sealed class SclUnsupportedStmt : SclStmt
    {
        public string Reason;
    }

    internal sealed class SclAssignStmt : SclStmt
    {
        public string Name;
        public string Field;
        public SclExpr Value;
    }

    internal sealed class SclCallStmt : SclStmt
    {
        public string Name;
        public List<SclArg> Args = new List<SclArg>();
    }

    internal sealed class SclIfStmt : SclStmt
    {
        public List<SclBranch> Branches = new List<SclBranch>();
        public List<SclStmt> ElseBody = new List<SclStmt>();
    }

    internal sealed class SclBranch
    {
        public SclExpr Condition;
        public List<SclStmt> Body = new List<SclStmt>();
    }

    internal sealed class SclCaseStmt : SclStmt
    {
        public SclExpr Selector;
        public List<SclCaseBranch> Branches = new List<SclCaseBranch>();
        public List<SclStmt> ElseBody = new List<SclStmt>();
    }

    internal sealed class SclCaseBranch
    {
        public List<double> Labels = new List<double>();
        public List<SclStmt> Body = new List<SclStmt>();
    }

    internal sealed class SclArg
    {
        public string Name;
        public SclExpr Value;
    }

    internal abstract class SclExpr
    {
    }

    internal sealed class SclLiteralExpr : SclExpr
    {
        public SclValueKind Kind;
        public bool BoolValue;
        public double NumberValue;
        public long TimeValue;
    }

    internal sealed class SclVarExpr : SclExpr
    {
        public string Name;
        public string Field;
    }

    internal sealed class SclUnaryExpr : SclExpr
    {
        public string Op;
        public SclExpr Operand;
    }

    internal sealed class SclBinaryExpr : SclExpr
    {
        public string Op;
        public SclExpr Left;
        public SclExpr Right;
    }

    internal sealed class SclCallExpr : SclExpr
    {
        public string Name;
        public List<SclArg> Args = new List<SclArg>();
    }

    // ---------------------------------------------------------------- 解析结果

    internal sealed class SclProgram
    {
        public string Code { get; private set; }
        public string[] Lines { get; private set; }
        public SclDeclarations Declarations { get; private set; }
        public List<SclStmt> Body { get; private set; }
        public List<string> Warnings { get; } = new List<string>();

        public static string[] SplitLines(string code)
        {
            if (code == null)
            {
                return new string[0];
            }

            return code.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        }

        public static SclProgram Parse(string code)
        {
            SclProgram program = new SclProgram();
            program.Code = code ?? string.Empty;
            program.Lines = SplitLines(program.Code);

            List<SclToken> tokens = SclLexer.Tokenize(program.Code);

            SclDeclarations decls = ParseDeclarations(tokens);
            program.Declarations = decls;

            int bodyIndex = -1;
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Kind == SclTokenKind.Keyword &&
                    string.Equals(tokens[i].Text, "BEGIN", StringComparison.OrdinalIgnoreCase))
                {
                    bodyIndex = i;
                    break;
                }
            }

            if (bodyIndex < 0)
            {
                program.Body = new List<SclStmt>();
                return program;
            }

            BodyParser parser = new BodyParser(tokens, bodyIndex + 1);
            program.Body = parser.ParseBody();
            program.Warnings.AddRange(parser.Warnings);
            return program;
        }

        private static SclDeclarations ParseDeclarations(List<SclToken> tokens)
        {
            SclDeclarations decls = new SclDeclarations();
            int i = 0;

            for (; i < tokens.Count; i++)
            {
                SclToken t = tokens[i];
                if (t.Kind == SclTokenKind.Keyword && IsBlockHeader(t.Text))
                {
                    decls.BlockType = t.Text.ToUpperInvariant();
                    if (i + 1 < tokens.Count &&
                        (tokens[i + 1].Kind == SclTokenKind.Ident || tokens[i + 1].Kind == SclTokenKind.Keyword))
                    {
                        decls.BlockName = tokens[i + 1].Text;
                        i++;
                    }
                    break;
                }
            }

            while (i < tokens.Count)
            {
                SclToken t = tokens[i];

                if (t.Kind == SclTokenKind.Keyword &&
                    string.Equals(t.Text, "BEGIN", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                if (t.Kind == SclTokenKind.Keyword && IsSection(t.Text))
                {
                    string section = MapSection(t.Text);
                    i++;

                    if (string.Equals(t.Text, "VAR", StringComparison.OrdinalIgnoreCase) && i < tokens.Count &&
                        tokens[i].Kind == SclTokenKind.Keyword &&
                        (string.Equals(tokens[i].Text, "RETAIN", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(tokens[i].Text, "NON_RETAIN", StringComparison.OrdinalIgnoreCase)))
                    {
                        i++;
                    }

                    List<SclToken> body = new List<SclToken>();
                    while (i < tokens.Count)
                    {
                        SclToken b = tokens[i];
                        if (b.Kind == SclTokenKind.Keyword &&
                            string.Equals(b.Text, "END_VAR", StringComparison.OrdinalIgnoreCase))
                        {
                            i++;
                            break;
                        }
                        body.Add(b);
                        i++;
                    }

                    ParseVarEntries(body, section, decls);
                    continue;
                }

                i++;
            }

            return decls;
        }

        private static bool IsBlockHeader(string text)
        {
            string t = text.ToUpperInvariant();
            return t == "FUNCTION_BLOCK" || t == "FUNCTION" || t == "ORGANIZATION_BLOCK"
                   || t == "DATA_BLOCK" || t == "TYPE";
        }

        private static bool IsSection(string text)
        {
            string t = text.ToUpperInvariant();
            return t == "VAR_INPUT" || t == "VAR_OUTPUT" || t == "VAR_IN_OUT" || t == "VAR_TEMP"
                   || t == "VAR_CONSTANT" || t == "VAR";
        }

        private static string MapSection(string text)
        {
            string t = text.ToUpperInvariant();
            switch (t)
            {
                case "VAR_INPUT": return "Input";
                case "VAR_OUTPUT": return "Output";
                case "VAR_IN_OUT": return "InOut";
                case "VAR_TEMP": return "Temp";
                case "VAR_CONSTANT": return "Constant";
                default: return "Static";
            }
        }

        private static void ParseVarEntries(List<SclToken> body, string section, SclDeclarations decls)
        {
            int i = 0;
            while (i < body.Count)
            {
                if (body[i].Kind != SclTokenKind.Ident || string.IsNullOrEmpty(body[i].Text))
                {
                    i++;
                    continue;
                }

                List<string> names = new List<string>();
                names.Add(body[i].Text);
                i++;

                while (i < body.Count && IsSymbol(body[i], ","))
                {
                    i++;
                    if (i < body.Count && body[i].Kind == SclTokenKind.Ident)
                    {
                        names.Add(body[i].Text);
                        i++;
                    }
                }

                if (i >= body.Count || !IsSymbol(body[i], ":"))
                {
                    while (i < body.Count && !IsSymbol(body[i], ";"))
                    {
                        i++;
                    }
                    if (i < body.Count)
                    {
                        i++;
                    }
                    continue;
                }

                i++;

                List<SclToken> typeTokens = new List<SclToken>();
                while (i < body.Count && !IsSymbol(body[i], ";") && !IsSymbol(body[i], ":="))
                {
                    typeTokens.Add(body[i]);
                    i++;
                }

                string typeName = JoinTokens(typeTokens);

                bool hasInit = false;
                double initNumber = 0;
                bool initBool = false;
                if (i < body.Count && IsSymbol(body[i], ":="))
                {
                    i++;
                    while (i < body.Count && !IsSymbol(body[i], ";"))
                    {
                        SclToken v = body[i];
                        if (v.Kind == SclTokenKind.Number)
                        {
                            hasInit = true;
                            initNumber = v.Number;
                        }
                        else if (v.Kind == SclTokenKind.Time)
                        {
                            hasInit = true;
                            initNumber = v.TimeMs;
                        }
                        else if (v.Kind == SclTokenKind.Keyword &&
                                 string.Equals(v.Text, "TRUE", StringComparison.OrdinalIgnoreCase))
                        {
                            hasInit = true;
                            initBool = true;
                        }
                        else if (v.Kind == SclTokenKind.Keyword &&
                                 string.Equals(v.Text, "FALSE", StringComparison.OrdinalIgnoreCase))
                        {
                            hasInit = true;
                            initBool = false;
                        }
                        i++;
                    }
                }

                if (i < body.Count && IsSymbol(body[i], ";"))
                {
                    i++;
                }

                SclValueKind kind = MapKind(typeName);
                foreach (string name in names)
                {
                    SclVarDecl decl = new SclVarDecl
                    {
                        Name = name,
                        TypeName = typeName,
                        Section = section,
                        Kind = kind,
                        HasInit = hasInit,
                        InitNumber = initNumber,
                        InitBool = initBool
                    };
                    decls.Vars.Add(decl);
                }
            }
        }

        private static string JoinTokens(List<SclToken> tokens)
        {
            string text = string.Empty;
            for (int i = 0; i < tokens.Count; i++)
            {
                if (i > 0)
                {
                    text += " ";
                }
                text += tokens[i].Text;
            }
            return text;
        }

        private static bool IsSymbol(SclToken token, string symbol)
        {
            return token.Kind == SclTokenKind.Symbol &&
                   string.Equals(token.Text, symbol, StringComparison.Ordinal);
        }

        private static SclValueKind MapKind(string typeName)
        {
            string t = typeName.Replace("\"", string.Empty).Trim().ToUpperInvariant();
            switch (t)
            {
                case "BOOL": return SclValueKind.Bool;
                case "INT":
                case "DINT":
                case "SINT":
                case "USINT":
                case "UINT":
                case "UDINT":
                case "BYTE":
                case "WORD":
                case "DWORD":
                case "LINT":
                case "ULINT": return SclValueKind.Int;
                case "REAL":
                case "LREAL": return SclValueKind.Real;
                case "TIME":
                case "LTIME":
                case "S5TIME": return SclValueKind.Time;
                default: return SclValueKind.Unknown;
            }
        }

        // ------------------------------------------------------------ 语句解析

        private sealed class BodyParser
        {
            private readonly List<SclToken> _tokens;
            private int _i;
            public readonly List<string> Warnings = new List<string>();

            public BodyParser(List<SclToken> tokens, int start)
            {
                _tokens = tokens;
                _i = start;
            }

            private SclToken Peek(int offset = 0)
            {
                int index = _i + offset;
                if (index >= _tokens.Count)
                {
                    return _tokens[_tokens.Count - 1];
                }
                return _tokens[index];
            }

            private SclToken Next()
            {
                SclToken t = Peek();
                if (_i < _tokens.Count - 1)
                {
                    _i++;
                }
                return t;
            }

            private bool IsKeyword(string keyword, int offset = 0)
            {
                SclToken t = Peek(offset);
                return t.Kind == SclTokenKind.Keyword &&
                       string.Equals(t.Text, keyword, StringComparison.OrdinalIgnoreCase);
            }

            private bool IsSymbol(string symbol, int offset = 0)
            {
                SclToken t = Peek(offset);
                return t.Kind == SclTokenKind.Symbol && string.Equals(t.Text, symbol, StringComparison.Ordinal);
            }

            private void ExpectKeyword(string keyword)
            {
                if (!IsKeyword(keyword))
                {
                    throw Error("这里应当是 " + keyword);
                }
                Next();
            }

            private void ExpectSymbol(string symbol)
            {
                if (!IsSymbol(symbol))
                {
                    throw Error("这里应当是 \"" + symbol + "\"");
                }
                Next();
            }

            private void OptionalSymbol(string symbol)
            {
                if (IsSymbol(symbol))
                {
                    Next();
                }
            }

            private SclParseException Error(string message)
            {
                SclToken t = Peek();
                return new SclParseException(t.Line, message + ",实际读到 \"" + t.Text + "\"");
            }

            private bool IsBlockEnd()
            {
                SclToken t = Peek();
                if (t.Kind == SclTokenKind.End)
                {
                    return true;
                }

                if (t.Kind != SclTokenKind.Keyword)
                {
                    return false;
                }

                string k = t.Text.ToUpperInvariant();
                return k == "END_FUNCTION_BLOCK" || k == "END_FUNCTION" || k == "END_ORGANIZATION_BLOCK"
                       || k == "END_DATA_BLOCK" || k == "END_TYPE";
            }

            public List<SclStmt> ParseBody()
            {
                List<SclStmt> list = new List<SclStmt>();
                while (!IsBlockEnd())
                {
                    SclStmt stmt = ParseStatement();
                    if (stmt != null)
                    {
                        list.Add(stmt);
                    }
                }
                return list;
            }

            private List<SclStmt> ParseUntil(params string[] stopKeywords)
            {
                List<SclStmt> list = new List<SclStmt>();
                while (!IsBlockEnd() && !IsStopKeyword(stopKeywords))
                {
                    SclStmt stmt = ParseStatement();
                    if (stmt != null)
                    {
                        list.Add(stmt);
                    }
                }
                return list;
            }

            private bool IsStopKeyword(string[] keywords)
            {
                SclToken t = Peek();
                if (t.Kind != SclTokenKind.Keyword)
                {
                    return false;
                }
                foreach (string k in keywords)
                {
                    if (string.Equals(t.Text, k, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                return false;
            }

            private SclStmt ParseStatement()
            {
                SclToken t = Peek();
                int line = t.Line;

                if (t.Kind == SclTokenKind.End)
                {
                    return null;
                }

                // SCL 里本地变量/多实例写作 #T1(IN := ...) 或 #T1.Q,解析语句时先吃掉 #
                if (t.Kind == SclTokenKind.Symbol && string.Equals(t.Text, "#", StringComparison.Ordinal))
                {
                    Next();
                    t = Peek();
                }

                if (t.Kind == SclTokenKind.Symbol)
                {
                    if (string.Equals(t.Text, ";", StringComparison.Ordinal))
                    {
                        Next();
                        return new SclEmptyStmt { Line = line };
                    }
                    throw Error("无法识别的语句");
                }

                if (t.Kind == SclTokenKind.Keyword)
                {
                    string k = t.Text.ToUpperInvariant();
                    switch (k)
                    {
                        case "IF":
                            return ParseIf();
                        case "CASE":
                            return ParseCase();
                        case "FOR":
                        case "WHILE":
                        case "REPEAT":
                            Warnings.Add("第 " + line + " 行的 " + k + " 循环暂不支持演练,已跳过。");
                            SkipBlock(k);
                            return new SclUnsupportedStmt { Line = line, Reason = k + " 循环" };
                        case "REGION":
                            Next();
                            while (!IsBlockEnd() && !IsKeyword("END_REGION"))
                            {
                                Next();
                            }
                            if (IsKeyword("END_REGION"))
                            {
                                Next();
                            }
                            return new SclEmptyStmt { Line = line };
                        case "RETURN":
                        case "EXIT":
                        case "CONTINUE":
                        case "GOTO":
                            while (!IsBlockEnd() && !IsSymbol(";"))
                            {
                                Next();
                            }
                            OptionalSymbol(";");
                            return new SclEmptyStmt { Line = line };
                        default:
                            throw Error("无法识别的语句");
                    }
                }

                if (t.Kind != SclTokenKind.Ident)
                {
                    throw Error("无法识别的语句");
                }

                string name = Next().Text;
                string field = null;
                if (IsSymbol("."))
                {
                    Next();
                    field = Next().Text;
                }

                if (IsSymbol(":="))
                {
                    Next();
                    SclExpr value = ParseExpr();
                    OptionalSymbol(";");
                    return new SclAssignStmt { Line = line, Name = name, Field = field, Value = value };
                }

                if (IsSymbol("("))
                {
                    List<SclArg> args = ParseArgs();
                    OptionalSymbol(";");
                    return new SclCallStmt { Line = line, Name = name, Args = args };
                }

                throw Error("语句结尾应当是 := 或 (");
            }

            private void SkipBlock(string keyword)
            {
                string endKeyword;
                switch (keyword)
                {
                    case "FOR": endKeyword = "END_FOR"; break;
                    case "WHILE": endKeyword = "END_WHILE"; break;
                    default: endKeyword = "END_REPEAT"; break;
                }

                int depth = 0;
                while (!IsBlockEnd())
                {
                    SclToken t = Peek();
                    if (t.Kind == SclTokenKind.Keyword)
                    {
                        string k = t.Text.ToUpperInvariant();
                        if (k == keyword)
                        {
                            depth++;
                        }
                        else if (k == endKeyword)
                        {
                            depth--;
                            Next();
                            if (depth <= 0)
                            {
                                OptionalSymbol(";");
                                return;
                            }
                            continue;
                        }
                    }
                    Next();
                }
            }

            private SclStmt ParseIf()
            {
                int line = Next().Line;
                SclIfStmt stmt = new SclIfStmt { Line = line };

                SclExpr condition = ParseExpr();
                ExpectKeyword("THEN");
                SclBranch branch = new SclBranch { Condition = condition };
                branch.Body = ParseUntil("ELSIF", "ELSE", "END_IF");
                stmt.Branches.Add(branch);

                while (IsKeyword("ELSIF"))
                {
                    Next();
                    SclBranch next = new SclBranch { Condition = ParseExpr() };
                    ExpectKeyword("THEN");
                    next.Body = ParseUntil("ELSIF", "ELSE", "END_IF");
                    stmt.Branches.Add(next);
                }

                if (IsKeyword("ELSE"))
                {
                    Next();
                    stmt.ElseBody = ParseUntil("END_IF");
                }

                ExpectKeyword("END_IF");
                OptionalSymbol(";");
                return stmt;
            }

            private SclStmt ParseCase()
            {
                int line = Next().Line;
                SclCaseStmt stmt = new SclCaseStmt { Line = line };
                stmt.Selector = ParseExpr();
                ExpectKeyword("OF");

                while (!IsBlockEnd())
                {
                    if (IsKeyword("ELSE"))
                    {
                        Next();
                        stmt.ElseBody = ParseUntil("END_CASE");
                        break;
                    }

                    if (IsKeyword("END_CASE"))
                    {
                        break;
                    }

                    SclCaseBranch branch = new SclCaseBranch();
                    while (true)
                    {
                        if (Peek().Kind != SclTokenKind.Number)
                        {
                            throw Error("CASE 分支应当是数字");
                        }
                        branch.Labels.Add(Next().Number);
                        if (IsSymbol(".."))
                        {
                            Next();
                            if (Peek().Kind == SclTokenKind.Number)
                            {
                                branch.Labels.Add(Next().Number);
                            }
                        }
                        if (IsSymbol(","))
                        {
                            Next();
                            continue;
                        }
                        break;
                    }

                    ExpectSymbol(":");
                    branch.Body = ParseUntilCaseLabel();
                    stmt.Branches.Add(branch);
                }

                ExpectKeyword("END_CASE");
                OptionalSymbol(";");
                return stmt;
            }

            private List<SclStmt> ParseUntilCaseLabel()
            {
                List<SclStmt> list = new List<SclStmt>();
                while (!IsBlockEnd() && !IsKeyword("ELSE") && !IsKeyword("END_CASE") && !IsCaseLabelStart())
                {
                    SclStmt stmt = ParseStatement();
                    if (stmt != null)
                    {
                        list.Add(stmt);
                    }
                }
                return list;
            }

            private bool IsCaseLabelStart()
            {
                if (Peek().Kind != SclTokenKind.Number)
                {
                    return false;
                }
                SclToken next = Peek(1);
                return next.Kind == SclTokenKind.Symbol &&
                       (next.Text == ":" || next.Text == "," || next.Text == "..");
            }

            // -------------------------------------------------- 表达式

            private List<SclArg> ParseArgs()
            {
                ExpectSymbol("(");
                List<SclArg> args = new List<SclArg>();
                if (IsSymbol(")"))
                {
                    Next();
                    return args;
                }

                while (true)
                {
                    string paramName = null;
                    if (Peek().Kind == SclTokenKind.Ident &&
                        (IsSymbol(":=", 1) || IsSymbol("=>", 1)))
                    {
                        paramName = Next().Text;
                        Next();
                    }

                    SclArg arg = new SclArg { Name = paramName, Value = ParseExpr() };
                    args.Add(arg);

                    if (IsSymbol(","))
                    {
                        Next();
                        continue;
                    }
                    break;
                }

                ExpectSymbol(")");
                return args;
            }

            private SclExpr ParseExpr()
            {
                return ParseOr();
            }

            private SclExpr ParseOr()
            {
                SclExpr left = ParseXor();
                while (IsKeyword("OR"))
                {
                    Next();
                    left = new SclBinaryExpr { Op = "OR", Left = left, Right = ParseXor() };
                }
                return left;
            }

            private SclExpr ParseXor()
            {
                SclExpr left = ParseAnd();
                while (IsKeyword("XOR"))
                {
                    Next();
                    left = new SclBinaryExpr { Op = "XOR", Left = left, Right = ParseAnd() };
                }
                return left;
            }

            private SclExpr ParseAnd()
            {
                SclExpr left = ParseComparison();
                while (IsKeyword("AND"))
                {
                    Next();
                    left = new SclBinaryExpr { Op = "AND", Left = left, Right = ParseComparison() };
                }
                return left;
            }

            private SclExpr ParseComparison()
            {
                SclExpr left = ParseAdd();
                while (true)
                {
                    SclToken t = Peek();
                    if (t.Kind != SclTokenKind.Symbol)
                    {
                        break;
                    }
                    if (t.Text != "=" && t.Text != "<>" && t.Text != "<" && t.Text != "<=" &&
                        t.Text != ">" && t.Text != ">=")
                    {
                        break;
                    }
                    Next();
                    left = new SclBinaryExpr { Op = t.Text, Left = left, Right = ParseAdd() };
                }
                return left;
            }

            private SclExpr ParseAdd()
            {
                SclExpr left = ParseMul();
                while (IsSymbol("+") || IsSymbol("-"))
                {
                    string op = Next().Text;
                    left = new SclBinaryExpr { Op = op, Left = left, Right = ParseMul() };
                }
                return left;
            }

            private SclExpr ParseMul()
            {
                SclExpr left = ParseUnary();
                while (IsSymbol("*") || IsSymbol("/") || IsKeyword("MOD"))
                {
                    string op = Next().Text;
                    left = new SclBinaryExpr { Op = op, Left = left, Right = ParseUnary() };
                }
                return left;
            }

            private SclExpr ParseUnary()
            {
                if (IsKeyword("NOT"))
                {
                    Next();
                    return new SclUnaryExpr { Op = "NOT", Operand = ParseUnary() };
                }

                if (IsSymbol("-") || IsSymbol("+"))
                {
                    string op = Next().Text;
                    SclExpr inner = ParseUnary();
                    if (op == "-")
                    {
                        return new SclUnaryExpr { Op = "-", Operand = inner };
                    }
                    return inner;
                }

                return ParsePrimary();
            }

            private SclExpr ParsePrimary()
            {
                // 本地变量/多实例引用,TIA SCL 写成 #T1.Q
                if (IsSymbol("#"))
                {
                    Next();
                }

                SclToken t = Peek();

                if (t.Kind == SclTokenKind.Number)
                {
                    Next();
                    return new SclLiteralExpr
                    {
                        Kind = t.Text.IndexOf('.') >= 0 ? SclValueKind.Real : SclValueKind.Int,
                        NumberValue = t.Number
                    };
                }

                if (t.Kind == SclTokenKind.Time)
                {
                    Next();
                    return new SclLiteralExpr { Kind = SclValueKind.Time, TimeValue = t.TimeMs };
                }

                if (t.Kind == SclTokenKind.Keyword &&
                    (string.Equals(t.Text, "TRUE", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(t.Text, "FALSE", StringComparison.OrdinalIgnoreCase)))
                {
                    Next();
                    return new SclLiteralExpr
                    {
                        Kind = SclValueKind.Bool,
                        BoolValue = string.Equals(t.Text, "TRUE", StringComparison.OrdinalIgnoreCase)
                    };
                }

                if (IsSymbol("("))
                {
                    Next();
                    SclExpr inner = ParseExpr();
                    ExpectSymbol(")");
                    return inner;
                }

                if (t.Kind == SclTokenKind.Ident)
                {
                    Next();
                    string name = t.Text;

                    if (IsSymbol("("))
                    {
                        SclCallExpr call = new SclCallExpr { Name = name };
                        call.Args = ParseArgs();
                        return call;
                    }

                    string field = null;
                    if (IsSymbol("."))
                    {
                        Next();
                        field = Next().Text;
                    }

                    return new SclVarExpr { Name = name, Field = field };
                }

                throw Error("表达式不完整");
            }
        }
    }
}
