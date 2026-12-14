using System;
using System.Collections.Generic;
using System.Globalization;

namespace TiaOpennessController.Ui
{
    /// <summary>
    /// 一个变量的当前值。演练页用自己的小解释器,不依赖博途,所以可以让代码"先跑起来"。
    /// </summary>
    internal struct SimValue
    {
        public SclValueKind Kind;
        public bool BoolValue;
        public double NumberValue;
        public long TimeValue;

        public static SimValue Bool(bool value)
        {
            return new SimValue { Kind = SclValueKind.Bool, BoolValue = value, NumberValue = value ? 1 : 0 };
        }

        public static SimValue Number(double value, SclValueKind kind)
        {
            return new SimValue { Kind = kind, NumberValue = value, BoolValue = value != 0 };
        }

        public static SimValue Time(long ms)
        {
            return new SimValue { Kind = SclValueKind.Time, TimeValue = ms, NumberValue = ms };
        }

        public static SimValue Zero(SclValueKind kind)
        {
            switch (kind)
            {
                case SclValueKind.Bool: return Bool(false);
                case SclValueKind.Time: return Time(0);
                case SclValueKind.Int:
                case SclValueKind.Real: return Number(0, kind);
                default: return new SimValue { Kind = SclValueKind.Unknown };
            }
        }

        public bool AsBool()
        {
            if (Kind == SclValueKind.Bool)
            {
                return BoolValue;
            }
            if (Kind == SclValueKind.Time)
            {
                return TimeValue != 0;
            }
            return NumberValue != 0;
        }

        public double AsNumber()
        {
            if (Kind == SclValueKind.Time)
            {
                return TimeValue;
            }
            if (Kind == SclValueKind.Bool)
            {
                return BoolValue ? 1 : 0;
            }
            return NumberValue;
        }

        public long AsTime()
        {
            if (Kind == SclValueKind.Time)
            {
                return TimeValue;
            }
            return (long)AsNumber();
        }
    }

    internal sealed class SimSlot
    {
        public string Name;
        public string Section;
        public SclValueKind Kind;
        public bool BoolValue;
        public double NumberValue;
        public long TimeValue;

        public SimValue Read()
        {
            switch (Kind)
            {
                case SclValueKind.Bool: return SimValue.Bool(BoolValue);
                case SclValueKind.Time: return SimValue.Time(TimeValue);
                default: return SimValue.Number(NumberValue, Kind);
            }
        }

        public void Write(SimValue value)
        {
            if (Kind == SclValueKind.Unknown)
            {
                Kind = value.Kind == SclValueKind.Unknown ? SclValueKind.Real : value.Kind;
            }

            switch (Kind)
            {
                case SclValueKind.Bool:
                    BoolValue = value.AsBool();
                    NumberValue = BoolValue ? 1 : 0;
                    break;
                case SclValueKind.Time:
                    TimeValue = value.AsTime();
                    NumberValue = TimeValue;
                    break;
                case SclValueKind.Int:
                    NumberValue = Math.Round(value.AsNumber());
                    break;
                default:
                    NumberValue = value.AsNumber();
                    break;
            }
        }
    }

    internal sealed class SimInstance
    {
        public string Name;
        public SclValueKind Kind;
        public bool In;
        public long Pt;
        public bool Q;
        public long Et;
        public bool Clk;

        public SimValue ReadField(string field)
        {
            string f = (field ?? string.Empty).ToUpperInvariant();
            if (f == "Q") return SimValue.Bool(Q);
            if (f == "ET") return SimValue.Time(Et);
            if (f == "IN") return SimValue.Bool(In);
            if (f == "PT") return SimValue.Time(Pt);
            if (f == "CLK") return SimValue.Bool(Clk);
            return SimValue.Bool(false);
        }
    }

    /// <summary>小型软 PLC:按扫描周期执行解析后的 SCL 语句,并记录本次扫描执行过的行。</summary>
    internal sealed class SimEngine
    {
        private readonly SclProgram _program;
        private readonly Dictionary<string, SimSlot> _slots =
            new Dictionary<string, SimSlot>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, SimInstance> _instances =
            new Dictionary<string, SimInstance>(StringComparer.OrdinalIgnoreCase);
        private readonly List<int> _trace = new List<int>();
        private readonly HashSet<string> _warned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private double _delta;

        public SimEngine(SclProgram program)
        {
            _program = program;
            BuildSlots();
            CollectUndeclared();
            Reset();
        }

        public SclDeclarations Declarations
        {
            get { return _program.Declarations; }
        }

        public int ScanCount { get; private set; }
        public double ElapsedMs { get; private set; }
        public IReadOnlyList<string> Warnings
        {
            get
            {
                List<string> list = new List<string>(_program.Warnings);
                foreach (string w in _warned)
                {
                    list.Add(w);
                }
                return list;
            }
        }

        public List<SclVarDecl> Inputs
        {
            get
            {
                List<SclVarDecl> list = new List<SclVarDecl>();
                foreach (SclVarDecl v in _program.Declarations.Vars)
                {
                    if (string.Equals(v.Section, "Input", StringComparison.OrdinalIgnoreCase) &&
                        v.Kind != SclValueKind.Unknown)
                    {
                        list.Add(v);
                    }
                }
                return list;
            }
        }

        public List<SclVarDecl> Outputs
        {
            get
            {
                List<SclVarDecl> list = new List<SclVarDecl>();
                foreach (SclVarDecl v in _program.Declarations.Vars)
                {
                    if (string.Equals(v.Section, "Output", StringComparison.OrdinalIgnoreCase) &&
                        v.Kind != SclValueKind.Unknown)
                    {
                        list.Add(v);
                    }
                }
                return list;
            }
        }

        /// <summary>内部变量、定时器,以及没有声明但代码里用到的变量。</summary>
        public List<string> OtherNames
        {
            get
            {
                List<string> list = new List<string>();
                foreach (SclVarDecl v in _program.Declarations.Vars)
                {
                    if (!string.Equals(v.Section, "Input", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(v.Section, "Output", StringComparison.OrdinalIgnoreCase))
                    {
                        list.Add(v.Name);
                    }
                }
                foreach (string name in _slots.Keys)
                {
                    SclVarDecl decl = _program.Declarations.Find(name);
                    if (decl == null)
                    {
                        bool isInstance = _instances.ContainsKey(name);
                        if (!isInstance)
                        {
                            list.Add(name);
                        }
                    }
                }
                return list;
            }
        }

        public SclValueKind KindOf(string name)
        {
            SimSlot slot = FindSlot(name);
            if (slot != null)
            {
                return slot.Kind;
            }
            SimInstance instance = FindInstance(name);
            return instance == null ? SclValueKind.Unknown : instance.Kind;
        }

        public bool IsInstance(string name)
        {
            return _instances.ContainsKey(name);
        }

        public bool GetBool(string name)
        {
            SimSlot slot = FindSlot(name);
            return slot != null && slot.Read().AsBool();
        }

        public double GetNumber(string name)
        {
            SimSlot slot = FindSlot(name);
            return slot == null ? 0 : slot.Read().AsNumber();
        }

        public string Describe(string name)
        {
            SimInstance instance = FindInstance(name);
            if (instance != null)
            {
                if (instance.Kind == SclValueKind.Bool)
                {
                    return "Q=" + (instance.Q ? "TRUE" : "FALSE");
                }
                return "Q=" + (instance.Q ? "TRUE" : "FALSE") + "  ET=" + FormatSeconds(instance.Et);
            }

            SimSlot slot = FindSlot(name);
            if (slot == null)
            {
                return "—";
            }

            if (slot.Kind == SclValueKind.Bool)
            {
                return slot.Read().AsBool() ? "TRUE" : "FALSE";
            }
            if (slot.Kind == SclValueKind.Time)
            {
                return FormatSeconds(slot.Read().AsTime());
            }
            if (slot.Kind == SclValueKind.Int)
            {
                return ((long)Math.Round(slot.Read().AsNumber())).ToString(CultureInfo.InvariantCulture);
            }
            if (slot.Kind == SclValueKind.Real)
            {
                return slot.Read().AsNumber().ToString("0.###", CultureInfo.InvariantCulture);
            }
            return "—";
        }

        public static string FormatSeconds(long ms)
        {
            if (ms >= 60 * 1000)
            {
                return (ms / 60000.0).ToString("0.0", CultureInfo.InvariantCulture) + " min";
            }
            return (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s";
        }

        public void SetBoolInput(string name, bool value)
        {
            SimSlot slot = EnsureSlot(name);
            slot.Kind = SclValueKind.Bool;
            slot.Write(SimValue.Bool(value));
        }

        public void SetNumberInput(string name, double value)
        {
            SimSlot slot = EnsureSlot(name);
            if (slot.Kind == SclValueKind.Unknown)
            {
                slot.Kind = SclValueKind.Int;
            }
            slot.Write(SimValue.Number(value, slot.Kind));
        }

        public void Reset()
        {
            foreach (SimSlot slot in _slots.Values)
            {
                SclValueKind kind = slot.Kind == SclValueKind.Unknown ? SclValueKind.Unknown : slot.Kind;
                slot.Write(SimValue.Zero(kind));
                slot.Kind = kind;
            }

            foreach (SimInstance instance in _instances.Values)
            {
                instance.In = false;
                instance.Q = false;
                instance.Et = 0;
                instance.Clk = false;
            }

            ScanCount = 0;
            ElapsedMs = 0;
            _trace.Clear();
        }

        /// <summary>执行一次扫描,返回本次执行到的行号(用于高亮动画)。</summary>
        public List<int> Scan(double deltaMs)
        {
            _delta = deltaMs < 0 ? 0 : deltaMs;
            ElapsedMs += _delta;
            ScanCount++;
            _trace.Clear();

            foreach (SclStmt stmt in _program.Body)
            {
                Exec(stmt);
            }

            return _trace;
        }

        // ------------------------------------------------------------ 变量表

        private void BuildSlots()
        {
            foreach (SclVarDecl decl in _program.Declarations.Vars)
            {
                if (decl.IsTimerOrEdge)
                {
                    string type = decl.TypeName.Replace("\"", string.Empty).Trim().ToUpperInvariant();
                    SclValueKind kind = type == "R_TRIG" || type == "F_TRIG" ? SclValueKind.Bool : SclValueKind.Time;
                    _instances[decl.Name] = new SimInstance
                    {
                        Name = decl.Name,
                        Kind = kind,
                        Pt = 0
                    };
                    continue;
                }

                if (decl.Kind == SclValueKind.Unknown)
                {
                    continue;
                }

                SimSlot slot = new SimSlot
                {
                    Name = decl.Name,
                    Section = decl.Section,
                    Kind = decl.Kind
                };

                if (decl.HasInit)
                {
                    if (decl.Kind == SclValueKind.Bool)
                    {
                        slot.Write(SimValue.Bool(decl.InitBool));
                    }
                    else if (decl.Kind == SclValueKind.Time)
                    {
                        slot.Write(SimValue.Time((long)decl.InitNumber));
                    }
                    else
                    {
                        slot.Write(SimValue.Number(decl.InitNumber, decl.Kind));
                    }
                }
                else
                {
                    slot.Write(SimValue.Zero(decl.Kind));
                }

                _slots[decl.Name] = slot;
            }
        }

        private void CollectUndeclared()
        {
            foreach (SclStmt stmt in _program.Body)
            {
                CollectStmt(stmt);
            }
        }

        private void CollectStmt(SclStmt stmt)
        {
            if (stmt is SclAssignStmt assign)
            {
                EnsureSlot(assign.Name);
                CollectExpr(assign.Value);
                return;
            }

            if (stmt is SclCallStmt call)
            {
                if (FindInstance(call.Name) == null && _program.Declarations.Find(call.Name) == null)
                {
                    EnsureSlot(call.Name);
                }
                foreach (SclArg arg in call.Args)
                {
                    CollectExpr(arg.Value);
                }
                return;
            }

            if (stmt is SclIfStmt ifStmt)
            {
                foreach (SclBranch branch in ifStmt.Branches)
                {
                    CollectExpr(branch.Condition);
                    foreach (SclStmt s in branch.Body)
                    {
                        CollectStmt(s);
                    }
                }
                foreach (SclStmt s in ifStmt.ElseBody)
                {
                    CollectStmt(s);
                }
                return;
            }

            if (stmt is SclCaseStmt caseStmt)
            {
                CollectExpr(caseStmt.Selector);
                foreach (SclCaseBranch branch in caseStmt.Branches)
                {
                    foreach (SclStmt s in branch.Body)
                    {
                        CollectStmt(s);
                    }
                }
                foreach (SclStmt s in caseStmt.ElseBody)
                {
                    CollectStmt(s);
                }
            }
        }

        private void CollectExpr(SclExpr expr)
        {
            if (expr == null)
            {
                return;
            }

            if (expr is SclVarExpr varExpr)
            {
                if (varExpr.Field == null || FindInstance(varExpr.Name) == null)
                {
                    EnsureSlot(varExpr.Name);
                }
                return;
            }

            if (expr is SclUnaryExpr unary)
            {
                CollectExpr(unary.Operand);
                return;
            }

            if (expr is SclBinaryExpr binary)
            {
                CollectExpr(binary.Left);
                CollectExpr(binary.Right);
                return;
            }

            if (expr is SclCallExpr call)
            {
                foreach (SclArg arg in call.Args)
                {
                    CollectExpr(arg.Value);
                }
            }
        }

        private SimSlot EnsureSlot(string name)
        {
            SimSlot slot = FindSlot(name);
            if (slot != null)
            {
                return slot;
            }

            if (!string.IsNullOrEmpty(name) && FindInstance(name) != null)
            {
                // 实例名不应该当成普通变量
                SimSlot placeholder = new SimSlot { Name = name, Section = "Instance", Kind = SclValueKind.Unknown };
                _slots[name] = placeholder;
                return placeholder;
            }

            SimSlot created = new SimSlot { Name = name, Section = "Auto", Kind = SclValueKind.Unknown };
            _slots[name] = created;
            return created;
        }

        private SimSlot FindSlot(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }
            SimSlot slot = null;
            if (_slots.TryGetValue(name, out slot))
            {
                return slot;
            }
            return null;
        }

        private SimInstance FindInstance(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }
            SimInstance instance = null;
            if (_instances.TryGetValue(name, out instance))
            {
                return instance;
            }
            return null;
        }

        // ------------------------------------------------------------ 执行

        private void Exec(SclStmt stmt)
        {
            if (stmt is SclEmptyStmt || stmt == null)
            {
                return;
            }

            if (stmt is SclUnsupportedStmt)
            {
                _trace.Add(stmt.Line);
                return;
            }

            if (_trace.Count < 400)
            {
                _trace.Add(stmt.Line);
            }

            if (stmt is SclAssignStmt assign)
            {
                Assign(assign.Name, assign.Field, Eval(assign.Value));
                return;
            }

            if (stmt is SclCallStmt call)
            {
                ExecCall(call);
                return;
            }

            if (stmt is SclIfStmt ifStmt)
            {
                foreach (SclBranch branch in ifStmt.Branches)
                {
                    if (Eval(branch.Condition).AsBool())
                    {
                        foreach (SclStmt s in branch.Body)
                        {
                            Exec(s);
                        }
                        return;
                    }
                }
                foreach (SclStmt s in ifStmt.ElseBody)
                {
                    Exec(s);
                }
                return;
            }

            if (stmt is SclCaseStmt caseStmt)
            {
                double value = Math.Round(Eval(caseStmt.Selector).AsNumber());
                foreach (SclCaseBranch branch in caseStmt.Branches)
                {
                    bool match = false;
                    foreach (double label in branch.Labels)
                    {
                        if (Math.Abs(label - value) < 0.0001)
                        {
                            match = true;
                            break;
                        }
                    }
                    if (match)
                    {
                        foreach (SclStmt s in branch.Body)
                        {
                            Exec(s);
                        }
                        return;
                    }
                }
                foreach (SclStmt s in caseStmt.ElseBody)
                {
                    Exec(s);
                }
            }
        }

        private void Assign(string name, string field, SimValue value)
        {
            if (!string.IsNullOrEmpty(field))
            {
                // 只支持给实例的输出字段赋值(实际很少这么写),其余忽略
                SimInstance instance = FindInstance(name);
                if (instance != null && value.Kind == SclValueKind.Bool)
                {
                    instance.Q = value.AsBool();
                }
                return;
            }

            SimSlot slot = EnsureSlot(name);
            slot.Write(value);
        }

        private void ExecCall(SclCallStmt call)
        {
            SimInstance instance = FindInstance(call.Name);
            if (instance == null)
            {
                string typeName = null;
                SclVarDecl decl = _program.Declarations.Find(call.Name);
                if (decl != null)
                {
                    typeName = decl.TypeName;
                }

                if (typeName != null)
                {
                    // 声明成别的 FB 时,演练里只保留调用,不执行内部逻辑
                    if (!_warned.Contains(call.Name))
                    {
                        _warned.Add(call.Name);
                    }
                }
                return;
            }

            string type = null;
            SclVarDecl declForType = _program.Declarations.Find(call.Name);
            if (declForType != null)
            {
                type = declForType.TypeName.Replace("\"", string.Empty).Trim().ToUpperInvariant();
            }

            if (type == "TON" || type == "TON_TIME" || type == "TOF" || type == "TOF_TIME"
                || type == "TP" || type == "TP_TIME")
            {
                bool inValue = ToBool(ArgValue(call, "IN", 0));
                long pt = ToTime(ArgValue(call, "PT", 1));
                bool isTof = type.StartsWith("TOF");

                if (isTof)
                {
                    if (inValue)
                    {
                        instance.Q = true;
                        instance.Et = 0;
                    }
                    else if (instance.Q)
                    {
                        instance.Et += (long)_delta;
                        if (instance.Et >= pt)
                        {
                            instance.Q = false;
                            instance.Et = pt;
                        }
                    }
                }
                else
                {
                    if (inValue)
                    {
                        if (!instance.In)
                        {
                            instance.Et = 0;
                        }
                        instance.Et += (long)_delta;
                        if (instance.Et >= pt)
                        {
                            instance.Et = pt;
                            instance.Q = true;
                        }
                    }
                    else
                    {
                        instance.Et = 0;
                        instance.Q = false;
                    }
                }

                instance.In = inValue;
                instance.Pt = pt;
                return;
            }

            if (type == "R_TRIG")
            {
                bool clk = ToBool(ArgValue(call, "CLK", 0));
                instance.Q = clk && !instance.Clk;
                instance.Clk = clk;
                return;
            }

            if (type == "F_TRIG")
            {
                bool clk = ToBool(ArgValue(call, "CLK", 0));
                instance.Q = !clk && instance.Clk;
                instance.Clk = clk;
            }
        }

        private SimValue ArgValue(SclCallStmt call, string paramName, int position)
        {
            foreach (SclArg arg in call.Args)
            {
                if (arg.Name != null && string.Equals(arg.Name, paramName, StringComparison.OrdinalIgnoreCase))
                {
                    return Eval(arg.Value);
                }
            }

            if (position >= 0 && position < call.Args.Count)
            {
                SclArg arg = call.Args[position];
                if (arg.Name == null)
                {
                    return Eval(arg.Value);
                }
            }

            return SimValue.Zero(SclValueKind.Bool);
        }

        private bool ToBool(SimValue value)
        {
            return value.AsBool();
        }

        private long ToTime(SimValue value)
        {
            return value.AsTime();
        }

        private SimValue Eval(SclExpr expr)
        {
            if (expr == null)
            {
                return SimValue.Zero(SclValueKind.Bool);
            }

            if (expr is SclLiteralExpr literal)
            {
                if (literal.Kind == SclValueKind.Bool)
                {
                    return SimValue.Bool(literal.BoolValue);
                }
                if (literal.Kind == SclValueKind.Time)
                {
                    return SimValue.Time(literal.TimeValue);
                }
                return SimValue.Number(literal.NumberValue, literal.Kind);
            }

            if (expr is SclVarExpr varExpr)
            {
                if (!string.IsNullOrEmpty(varExpr.Field))
                {
                    SimInstance instance = FindInstance(varExpr.Name);
                    if (instance != null)
                    {
                        return instance.ReadField(varExpr.Field);
                    }
                }

                SimSlot slot = EnsureSlot(varExpr.Name);
                return slot.Read();
            }

            if (expr is SclUnaryExpr unary)
            {
                SimValue inner = Eval(unary.Operand);
                if (string.Equals(unary.Op, "NOT", StringComparison.OrdinalIgnoreCase))
                {
                    return SimValue.Bool(!inner.AsBool());
                }
                return SimValue.Number(-inner.AsNumber(), inner.Kind == SclValueKind.Int ? SclValueKind.Int : SclValueKind.Real);
            }

            if (expr is SclBinaryExpr binary)
            {
                return EvalBinary(binary);
            }

            if (expr is SclCallExpr call)
            {
                return EvalConvert(call);
            }

            return SimValue.Zero(SclValueKind.Unknown);
        }

        private SimValue EvalBinary(SclBinaryExpr binary)
        {
            string op = binary.Op.ToUpperInvariant();

            if (op == "AND" || op == "OR" || op == "XOR")
            {
                bool leftBool = Eval(binary.Left).AsBool();
                bool rightBool = Eval(binary.Right).AsBool();
                if (op == "AND")
                {
                    return SimValue.Bool(leftBool && rightBool);
                }
                if (op == "OR")
                {
                    return SimValue.Bool(leftBool || rightBool);
                }
                return SimValue.Bool(leftBool ^ rightBool);
            }

            SimValue left = Eval(binary.Left);
            SimValue right = Eval(binary.Right);

            if (op == "=" || op == "<>" || op == "<" || op == "<=" || op == ">" || op == ">=")
            {
                bool result;
                if (left.Kind == SclValueKind.Bool && right.Kind == SclValueKind.Bool)
                {
                    result = CompareBool(op, left.BoolValue, right.BoolValue);
                }
                else
                {
                    result = CompareNumber(op, left.AsNumber(), right.AsNumber());
                }
                return SimValue.Bool(result);
            }

            if (op == "+" || op == "-" || op == "*" || op == "/" || op == "MOD")
            {
                bool isReal = left.Kind == SclValueKind.Real || right.Kind == SclValueKind.Real;
                double a = left.AsNumber();
                double b = right.AsNumber();

                if (op == "+")
                {
                    return SimValue.Number(a + b, isReal ? SclValueKind.Real : SclValueKind.Int);
                }
                if (op == "-")
                {
                    return SimValue.Number(a - b, isReal ? SclValueKind.Real : SclValueKind.Int);
                }
                if (op == "*")
                {
                    return SimValue.Number(a * b, isReal ? SclValueKind.Real : SclValueKind.Int);
                }
                if (b == 0)
                {
                    return SimValue.Number(0, isReal ? SclValueKind.Real : SclValueKind.Int);
                }
                if (op == "/")
                {
                    return SimValue.Number(isReal ? a / b : Math.Round(a / b), isReal ? SclValueKind.Real : SclValueKind.Int);
                }
                return SimValue.Number(Math.Round(a) % Math.Round(b), SclValueKind.Int);
            }

            return SimValue.Zero(SclValueKind.Unknown);
        }

        private static bool CompareBool(string op, bool left, bool right)
        {
            switch (op)
            {
                case "=": return left == right;
                case "<>": return left != right;
                default: return false;
            }
        }

        private static bool CompareNumber(string op, double left, double right)
        {
            switch (op)
            {
                case "=": return Math.Abs(left - right) < 0.000001;
                case "<>": return Math.Abs(left - right) >= 0.000001;
                case "<": return left < right;
                case "<=": return left <= right;
                case ">": return left > right;
                case ">=": return left >= right;
                default: return false;
            }
        }

        private SimValue EvalConvert(SclCallExpr call)
        {
            SimValue value = SimValue.Zero(SclValueKind.Unknown);
            if (call.Args.Count > 0)
            {
                value = Eval(call.Args[0].Value);
            }

            string name = call.Name.Replace("\"", string.Empty).ToUpperInvariant();
            if (name.EndsWith("TO_REAL", StringComparison.OrdinalIgnoreCase))
            {
                return SimValue.Number(value.AsNumber(), SclValueKind.Real);
            }
            if (name.EndsWith("TO_INT", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("TO_DINT", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("TO_SINT", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("TO_UINT", StringComparison.OrdinalIgnoreCase))
            {
                return SimValue.Number(Math.Round(value.AsNumber()), SclValueKind.Int);
            }
            if (name.EndsWith("TO_BOOL", StringComparison.OrdinalIgnoreCase))
            {
                return SimValue.Bool(value.AsBool());
            }
            if (name.EndsWith("TO_TIME", StringComparison.OrdinalIgnoreCase))
            {
                return SimValue.Time(value.AsTime());
            }
            return value;
        }
    }
}
