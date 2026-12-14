using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Ellipse = System.Windows.Shapes.Ellipse;
using Microsoft.Win32;

namespace TiaOpennessController.Ui
{
    public partial class MainWindow : Window
    {
        // 用 object 持有,避免在没装 Openness 的机器上因加载 Siemens 类型而崩溃
        private object _sessionHolder;

        private UiSession Session
        {
            get { return (UiSession)_sessionHolder; }
        }

        private LlmSettings _settings = new LlmSettings();
        // 放到 LocalAppData 而不是"文档":有的机器开了 Defender 受控文件夹访问,
        // 或者"文档"目录权限被改过,写进去会报"访问被拒绝"。
        private readonly string _outputDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TiaOpennessGenerated");

        /// <summary>最近一次出的练习题,批改时作为上下文。</summary>
        private string _currentExercise = string.Empty;

        /// <summary>上一次从编写页同步过来的代码,用来判断左侧是否被学员改过。</summary>
        private string _lastTutorCode = string.Empty;

        /// <summary>本会话里是否已经生成过 PLC 变量表(给上线检查用)。</summary>
        private bool _tagTableCreated;

        /// <summary>最近一次写入并编译是否通过(给上线检查用)。</summary>
        private bool _lastCompileOk;

        /// <summary>编写页和梯形图页各自挂着的附件(照片/PDF)。</summary>
        private readonly ObservableCollection<PromptAttachment> _writeAttachments =
            new ObservableCollection<PromptAttachment>();

        private readonly ObservableCollection<PromptAttachment> _ladderAttachments =
            new ObservableCollection<PromptAttachment>();

        /// <summary>全能 AI 页挂着的附件(照片/PDF),发送后清空。</summary>
        private readonly ObservableCollection<PromptAttachment> _agentAttachments =
            new ObservableCollection<PromptAttachment>();

        /// <summary>最近一次「上线检查」的完整结果,AI 修代码时作为输入。</summary>
        private string _lastCheckReport = string.Empty;

        /// <summary>非西门子平台最近一次生成的变量表内容,「按建议修改」时作为基线。</summary>
        private string _programTablePath;
        private string _programTableText;

        /// <summary>切换平台时程序里改写下拉选中项,用来避免 SelectionChanged 递归。</summary>
        private bool _switchingPlatform;

        /// <summary>最近一次生效的平台下标,取消切换时用它还原下拉。</summary>
        private int _appliedPlatformIndex;

        /// <summary>「AI 安装」页是否刚做过自动修复;此时环境要等注销重登才会生效。</summary>
        private bool _envAutoFixed;

        /// <summary>编写页「问 AI」的多轮对话记录(只保留最近几轮,避免请求越来越大)。</summary>
        private readonly List<KeyValuePair<string, string>> _aiChatHistory = new List<KeyValuePair<string, string>>();

        /// <summary>AI 最近一次回答,用来取里面的代码块。</summary>
        private string _aiLastReply = string.Empty;

        /// <summary>入门页自测题里动态生成的单选项,判分时逐题取选中项。</summary>
        private readonly List<RadioButton> _quizRadios = new List<RadioButton>();

        /// <summary>出题时放进左侧的空模板,学员照着填。</summary>
        private const string TutorExerciseTemplate =
            "FUNCTION_BLOCK \"练习\"\n" +
            "VAR_INPUT\n" +
            "    // 按题目补充输入变量,例如 启动 : Bool;\n" +
            "END_VAR\n" +
            "VAR_OUTPUT\n" +
            "    // 按题目补充输出变量,例如 电机 : Bool;\n" +
            "END_VAR\n" +
            "BEGIN\n" +
            "    // 在这里写逻辑,每条语句以分号结尾\n" +
            "END_FUNCTION_BLOCK";

        /// <summary>FC 课用的空白模板(没有静态区)。</summary>
        private const string TutorFcTemplate =
            "FUNCTION \"练习\" : Void\n" +
            "VAR_INPUT\n" +
            "    // 按题目补充输入变量\n" +
            "END_VAR\n" +
            "VAR_OUTPUT\n" +
            "    // 按题目补充输出变量\n" +
            "END_VAR\n" +
            "BEGIN\n" +
            "    // 纯计算/纯逻辑,不要声明 TON/R_TRIG\n" +
            "END_FUNCTION";

        /// <summary>DB 课用的空白模板。</summary>
        private const string TutorDbTemplate =
            "DATA_BLOCK \"DB_练习\"\n" +
            "{ S7_Optimized_Access := 'TRUE' }\n" +
            "VERSION : 0.1\n" +
            "   STRUCT\n" +
            "      // 按题目补充数据,例如 速度设定 : Int := 50;\n" +
            "   END_STRUCT;\n" +
            "BEGIN\n" +
            "END_DATA_BLOCK";

        /// <summary>OB 课用的空白模板。</summary>
        private const string TutorObTemplate =
            "ORGANIZATION_BLOCK \"Main\"\n" +
            "BEGIN\n" +
            "    // OB1 每周期执行;启动 OB 把块名改成 Startup\n" +
            "END_ORGANIZATION_BLOCK";


        private static readonly string[] Examples =
        {
            "写一个启保停电路:输入 启动、停止 为 Bool,输出 电机 为 Bool。",
            "写一个电机正反转控制:输入 正转、反转、停止 为 Bool,输出 正转输出、反转输出 为 Bool,并加互锁。",
            "写一个定时启停:输入 启动、停止 为 Bool,输出 风机 为 Bool,启动后延时 5 秒才输出。"
        };

        /// <summary>入门页的一节课,顺序按通用 PLC 知识模块排列。</summary>
        private sealed class Lesson
        {
            /// <summary>左栏分组标题,例如「基础篇」「模块2 硬件组态」。</summary>
            public string Group { get; set; }
            public string Title { get; set; }

            /// <summary>这节课对应的知识域标签,没有对应时留空。</summary>
            public string BookRef { get; set; }
            public string Intro { get; set; }
            public string Code { get; set; }
            public string Points { get; set; }

            /// <summary>在博途里要动手做的步骤。</summary>
            public string TiaSteps { get; set; }

            /// <summary>在本软件里怎么练。</summary>
            public string Practice { get; set; }
            public QuizItem[] Quiz { get; set; }
        }

        private sealed class QuizItem
        {
            public string Question { get; set; }
            public string[] Options { get; set; }
            public int Answer { get; set; }
            public string Explain { get; set; }
        }

        private static QuizItem Q(string question, string a, string b, string c, int answer, string explain)
        {
            return new QuizItem
            {
                Question = question,
                Options = new[] { a, b, c },
                Answer = answer,
                Explain = explain
            };
        }

        /// <summary>零基础教学内容,全部是静态文字,不需要联网。</summary>
        private static readonly Lesson[] Lessons =
        {
            new Lesson
            {
                Group = "基础篇",
                Title = "① PLC、博途和扫描周期",
                BookRef = "知识域 · TIA 工程与扫描周期",
                Intro = "PLC 是控制电机、阀门、传感器的工业电脑;博途(TIA Portal)是给它写程序的软件;SCL 是博途里用文字写逻辑的语言。程序不是执行一次就停,而是从上到下不停循环,一圈叫扫描周期。",
                Code = @"// 一句 SCL 的样子:启动接通时,让电机输出
IF 启动 THEN
    电机 := TRUE;
END_IF;",
                Points = @"· PLC = 可编程逻辑控制器,输入接按钮/传感器,输出接接触器/指示灯;
· 博途(TIA Portal)V15.1~V21 是西门子的编程软件,本软件负责把 SCL 写进你的博途项目;
· SCL 和梯形图(LAD)表达的是同一件事,只是 SCL 用文字;
· 扫描周期:读输入 → 从上到下执行程序 → 写输出,一直循环,所以程序能""记住""状态;
· 每句以分号结尾,// 后面是注释,不会被执行。",
                TiaSteps = @"1) 装好 TIA Portal V15.1~V21 中任意一个版本(安装时勾上 Openness),本软件才能写进你的项目;
2) 打开博途 → 创建新项目 → 添加设备 → 选 CPU 1214C DC/DC/DC;
3) 项目树里「程序块 → Main [OB1]」就是主程序所在的位置;
4) 点「编译」查语法,再「下载到设备」下到仿真 PLC(PLCSIM)或真机。",
                Practice = "「项目」页可以一键新建只含 CPU 的空项目;「演练」页能把逻辑跑起来看灯亮。",
                Quiz = new[]
                {
                    Q("PLC 的程序是怎样执行的?", "只执行一次就结束", "按扫描周期不停循环执行", "由用户每秒钟手动触发", 1,
                      "PLC 反复执行「读输入 → 执行程序 → 写输出」,一圈叫一个扫描周期,自锁、计数这类写法靠它才能保持状态。"),
                    Q("SCL 和梯形图(LAD)的关系是?", "两种完全不同的硬件", "同一种逻辑的两种表达方式", "SCL 只能做数学运算", 1,
                      "两者最终都编译成 PLC 可执行的程序,SCL 偏文字、LAD 偏图形,能力基本对等。")
                }
            },
            new Lesson
            {
                Group = "基础篇",
                Title = "② 变量、数据类型和变量表",
                BookRef = "知识域 · 变量与寻址",
                Intro = "每个信号都要先声明成变量并指定类型,块开头按用途分区写,每个分区以 END_VAR 结束。PLC 变量表再把符号名和真实地址(I0.0、Q0.0、M0.0)绑在一起。",
                Code = @"FUNCTION_BLOCK ""FB_变量示例""
VAR_INPUT
    启动 : Bool;      // 外部送进来的开关量
    数量 : Int;       // 16 位整数
END_VAR
VAR_OUTPUT
    电机 : Bool;      // 块往外送出去的信号
END_VAR
VAR
    计数 : Int;       // 静态变量,每次调用都保留
END_VAR
BEGIN
    ;
END_FUNCTION_BLOCK",
                Points = @"· Bool 只有 0/1(FALSE/TRUE);Int 是 16 位整数(-32768~32767);Real 是小数;Time 是时间(如 T#5S);
· VAR_INPUT 由外部给值,VAR_OUTPUT 由块里赋值,VAR 是静态变量(值一直保留),VAR_TEMP 是临时变量(每次调用清零);
· 变量表把「符号名」映射到「绝对地址」:输入 I0.0、输出 Q0.0、内部存储 M0.0;
· 声明顺序不能乱:分区 → 变量 → END_VAR,漏一个 END_VAR 整块都编译不过;
· 变量名区分大小写不严格,但必须和声明一致。",
                TiaSteps = @"1) 项目树 →「PLC 变量 → 默认变量表」→ 新建变量;
2) 依次填:「名称」启动、「数据类型」Bool、「地址」I0.0;输出填 Q0.0;内部中间变量用 M0.0;
3) 在程序里直接用符号名(启动、电机),博途会自动换算成地址;
4) 保存后编译,地址冲突或重复会在这里报错。",
                Practice = "「编写」页输完代码点「生成变量表」,会按 VAR_INPUT / VAR_OUTPUT 自动建好 I/Q 地址。",
                Quiz = new[]
                {
                    Q("要让一个值在两次调用之间保持不变,应该声明在哪?", "VAR_INPUT", "VAR_OUTPUT", "VAR(静态变量)", 2,
                      "VAR 区的变量属于块实例(背景 DB),值会一直保留;VAR_INPUT 由外部给值,VAR_OUTPUT 由块算出。"),
                    Q("PLC 变量表里 I0.0 表示什么?", "第 0 个输入字节的第 0 位", "第 0 个输出字节的第 0 位", "第 0 个内部存储位", 0,
                      "I = Input(输入)、Q = Output(输出)、M = 内部存储。I0.0 是输入字节 0 的第 0 位。")
                }
            },
            new Lesson
            {
                Group = "基础篇",
                Title = "③ 赋值、逻辑与 IF / CASE",
                BookRef = "知识域 · 指令与程序结构",
                Intro = "赋值用 :=,逻辑用 AND / OR / NOT,比较用 =、<>、>、<。判断用 IF,按编号选动作用 CASE。",
                Code = @"电机 := 启动 AND NOT 停止;        // 赋值用 := ,不是 =
计数 := 计数 + 1;                  // 用自己算自己
IF 启动 AND NOT 停止 THEN
    电机 := TRUE;
ELSIF 故障 THEN
    电机 := FALSE;
ELSE
    电机 := FALSE;
END_IF;

CASE 工位号 OF
    1: 动作 := 1;
    2: 动作 := 2;
    3, 4: 动作 := 3;
ELSE
    动作 := 0;
END_CASE;",
                Points = @"· 赋值写 := ,= 是比较;两者写混是最常见的编译错误;
· 优先级 NOT > AND > OR,不确定就加括号;
· 每个 IF 必须有 END_IF,每个 CASE 必须有 END_CASE,可以多层嵌套;
· CASE 适合按步骤号/工位号选动作,多个值用逗号合并;ELSE 用来兜底;
· Int 和 Real 不能直接混算,要 INT_TO_REAL / REAL_TO_INT 转换。",
                TiaSteps = @"1) 在 OB1 或 FB 的 BEGIN 之后写这些语句,每条以分号结尾;
2) 编译后看「编译信息」窗口,错误会指到具体行;
3) 用监控表把 工位号 改成 1、2、3,看 动作 是否跟着变;
4) 想让程序更直观,可以在博途里对同一逻辑用 LAD 画一遍做对照。",
                Practice = "「陪学」页点「出题」,写完让 AI 批改;「演练」页可以自己写一段跑起来看结果。",
                Quiz = new[]
                {
                    Q("下面哪句是「赋值」的正确写法?", "电机 = TRUE;", "电机 := TRUE;", "电机 == TRUE;", 1,
                      "SCL 的赋值是 :=;= 是比较运算,== 在 SCL 里不存在。"),
                    Q("IF 语句必须用什么收尾?", "END_CASE", "END_VAR", "END_IF", 2,
                      "IF…END_IF、CASE…END_CASE、块…END_FUNCTION_BLOCK,收尾关键字必须一一对应。")
                }
            },
            new Lesson
            {
                Group = "模块1 TIA 工程入门",
                Title = "模块1 · 一个完整的程序块",
                BookRef = "知识域 · TIA 工程与程序块",
                Intro = "实际工程都是先在博途里建项目、加设备,再写程序块。一个 SCL 块分三部分:声明变量、BEGIN 之后写逻辑、END_xx 收尾。",
                Code = @"FUNCTION_BLOCK ""FB_第一个程序""
VAR_INPUT
    启动 : Bool;      // 块外面送进来的信号
END_VAR
VAR_OUTPUT
    电机 : Bool;      // 块往外送出去的信号
END_VAR
BEGIN
    电机 := 启动;     // 真正的逻辑
END_FUNCTION_BLOCK",
                Points = @"· FUNCTION_BLOCK 是「功能块」,相当于一个可重复调用的子程序,块名不能和项目里已有的重复;
· VAR_INPUT 放输入变量,由外部给值;VAR_OUTPUT 放输出变量,由块里赋值;
· 每个分区都以 END_VAR 结束,BEGIN 之后才是执行的逻辑;
· 块尾必须写 END_FUNCTION_BLOCK(FC 是 END_FUNCTION,OB 是 END_ORGANIZATION_BLOCK);
· 统一按「项目 → 设备 → 程序块」的顺序,先建好项目再写代码。",
                TiaSteps = @"1) 博途 → 项目菜单 → 新建,填项目名和保存路径(建议单独建文件夹,方便以后备份);
2) 「添加新设备」→ 控制器 → SIMATIC S7-1200 → CPU 1214C DC/DC/DC → 确定;
3) 项目树里双击「Main [OB1]」,把语言切到 SCL,把上面的代码粘进去;
4) Ctrl+S 保存,再点「编译」检查语法。",
                Practice = "「项目」页「新建项目」可以直接产出只含 CPU 的 .ap15~.ap21 项目;「编写」页「生成 SCL 代码」产出的就是这种块。",
                Quiz = new[]
                {
                    Q("功能块(FB)的结尾应该写哪个关键字?", "END_FUNCTION", "END_FUNCTION_BLOCK", "END_ORGANIZATION_BLOCK", 1,
                      "FB 用 END_FUNCTION_BLOCK;FC 用 END_FUNCTION;OB 用 END_ORGANIZATION_BLOCK。三个关键字不能混用。"),
                    Q("新建项目时一般先加什么?", "先加 HMI 触摸屏", "先加 CPU 设备", "先加数据块", 1,
                      "项目的最小可运行单元是 CPU,加完 CPU 才有 OB1 可写;HMI、DB 都在此之后。")
                }
            },
            new Lesson
            {
                Group = "模块2 硬件组态",
                Title = "模块2 · 硬件组态决定 I/O 地址",
                BookRef = "知识域 · 硬件组态",
                Intro = "S7-1200 系统由 CPU、信号模块、电源等组成。硬件组态就是把实际接的模块在博途里摆好,组态结果直接决定每个 I/Q 的地址。",
                Code = @"// 组态里 CPU 1214C 本体:DI 14 点 / DO 10 点 / AI 2 点
// 变量表把符号绑定到硬件地址后,程序里只写符号名
电机 := 启动 AND NOT 停止;   // 启动 = I0.0,电机 = Q0.0",
                Points = @"· CPU 1214C DC/DC/DC:14 点数字输入、10 点数字输出、2 点模拟输入;
· 需要更多点位时在 CPU 右侧加信号模块(SM 1223 等),左侧只能放电源/通信模块;
· 组态里的 I/O 地址可以被修改,改完后变量表里的地址要跟着改;
· 输入地址用 I,输出地址用 Q,组态里显示的是字节.位(如 I0.0);
· 硬件组态必须「编译硬件」并与程序一起下载,否则真机地址对不上。",
                TiaSteps = @"1) 打开「设备组态」,在右侧目录里找到信号模块,拖到 CPU 右边的槽位;
2) 点中模块,在下方属性里看/改起始地址(如 I8.0、Q8.0);
3) 回到「PLC 变量」表,把新模块的点位补进变量表;
4) 右键设备 →「编译硬件」,再下载到设备。",
                Practice = "「项目」页点「自动获取」可直接接入你正在博途里编辑的项目,在「高级选项」里能看到它下面的 PLC。",
                Quiz = new[]
                {
                    Q("S7-1200 的信号模块一般装在哪一侧?", "CPU 左侧", "CPU 右侧", "随便哪一侧都一样", 1,
                      "S7-1200 的 CPU 右侧槽位放信号模块/通信模块,左侧只能放电源模块等。"),
                    Q("硬件组态里改了模块起始地址,程序里要注意什么?", "不用管,程序会自动变", "变量表里的地址要同步修改", "必须重新装博途", 1,
                      "程序里用的是变量表里的符号→地址映射,组态改了地址却不改变量表,就会读写到错误的点。")
                }
            },
            new Lesson
            {
                Group = "模块3 地址与变量",
                Title = "模块3 · 存储器与寻址方式",
                BookRef = "知识域 · 变量与寻址",
                Intro = "PLC 的数据都存在存储器里:输入映像 I、输出映像 Q、内部存储 M、数据块 DB。寻址就是告诉程序「去哪个地址取值」。",
                Code = @"// 位、字节、字、双字
位值 := ""DB1"".启动按钮;     // 单个位(0/1)
字节值 := ""DB1"".字节值;      // Byte:0~255
字值 := ""DB1"".字值;          // Word:0~65535
// 直接地址也能写,但推荐用符号名,改硬件时不用改程序
电机 := %I0.0 AND NOT %I0.1;",
                Points = @"· I = 输入映像,Q = 输出映像,M = 内部存储,DB = 数据块;
· 位地址写成 字节.位(如 I0.0);字节 MB0、字 MW0、双字 MD0;
· MW0 占用 MB0 和 MB1,地址不能重叠,否则数据会被覆盖;
· 操作数寻址有两种:绝对地址 %I0.0、符号地址(变量表里的名字),推荐后者;
· 数据块访问用 ""块名"".变量名,带引号是因为块名可能含中文。",
                TiaSteps = @"1) 打开「PLC 变量 → 默认变量表」,按变量清单逐条建变量(名称/类型/地址);
2) 内部中间量用 M 区(如 M0.0 表示""运行中""),别和 I/Q 混;
3) 程序里全部用符号名,编译时博途自动换成绝对地址;
4) 用「监控表」按地址查看实际值,确认读写的是同一个点。",
                Practice = "「编写」页「生成变量表」按 VAR_INPUT / VAR_OUTPUT 建 I/Q;「上线检查」会提示变量表是否已生成。",
                Quiz = new[]
                {
                    Q("MW10 会占用哪些字节?", "MB10 一个字节", "MB10 和 MB11", "MB8~MB11 四个字节", 1,
                      "字(Word)是 16 位 = 2 个字节:MW10 = MB10 + MB11;双字 MD10 才是 4 个字节。"),
                    Q("下面哪种写法更利于后期维护?", "程序里全写 %I0.0", "程序里用变量表里的符号名", "把地址写死在注释里", 1,
                      "符号寻址把「名字 → 地址」集中在变量表里,硬件改地址时只改变量表,程序不用动。")
                }
            },
            new Lesson
            {
                Group = "模块3 地址与变量",
                Title = "模块3 · 数据块 DB 的用法",
                BookRef = "知识域 · 数据块与变量",
                Intro = "数据块 DB 是一块专门存数据的内存,可以把配方、参数、状态集中放进去。分全局 DB(自己定义)和背景 DB(FB 调用时自动生成)。",
                Code = @"DATA_BLOCK ""DB_配方""
{ S7_Optimized_Access := 'TRUE' }
VERSION : 0.1
   STRUCT
      速度设定 : Int := 50;
      数量设定 : Int := 10;
      运行中 : Bool;
   END_STRUCT;
BEGIN
END_DATA_BLOCK",
                Points = @"· 全局 DB:自己新建、自己定义变量,谁都能读写;
· 背景 DB:调用 FB 时自动生成,存这个 FB 实例的静态变量,不要往里加自己的逻辑;
· 优化访问的 DB 支持符号访问、改结构不影响已有程序;标准访问才严格按偏移;
· 需要断电保持的数据,在 DB 变量属性里勾「保持性」;
· DB 里只存数据,不放程序 —— 程序放在 OB / FC / FB 里。",
                TiaSteps = @"1) 项目树 →「添加新块」→ 数据块(DB)→ 选「全局 DB」→ 起名 DB_配方;
2) 在表里加变量:速度设定 Int 初值 50、数量设定 Int 初值 10、运行中 Bool;
3) 程序里写成 ""DB_配方"".速度设定,符号名带双引号;
4) 编译后打开 DB 的「在线监控」,能看到实际值在变化。",
                Practice = "「编写」页把块类型选成「全局 DB」,生成的就是这种块;写入前「上线检查」会看它在项目里是否已存在。",
                Quiz = new[]
                {
                    Q("FB 的背景 DB 里存的是什么?", "FB 的静态变量(实例数据)", "FB 的程序代码", "HMI 画面", 0,
                      "背景 DB 是 FB 这个「实例」的记忆,存 VAR 区的静态变量;代码本身在 FB 里。"),
                    Q("想让数据断电后仍保留,应该怎么做?", "放在 VAR_TEMP 里", "在 DB 变量属性里勾选保持性", "每次上电手动赋值", 1,
                      "M 区和 DB 都可以设保持性;VAR_TEMP 每次调用都会重新初始化,不能用来保持数据。")
                }
            },
            new Lesson
            {
                Group = "模块4 循环与程序结构",
                Title = "模块4 · OB1 与编译下载调试",
                BookRef = "知识域 · 程序结构与 OB",
                Intro = "OB1(Main)是循环组织块,PLC 每个扫描周期都执行它一次,是所有程序的入口。写好的 FB/FC 要在 OB1 里被调用才会运行。",
                Code = @"ORGANIZATION_BLOCK ""Main""
VAR
    实例1 : ""FB_启保停"";        // FB 的实例(背景 DB)
END_VAR
BEGIN
    实例1(启动 := ""启动"", 停止 := ""停止"");
    电机 := 实例1.电机;          // 把 FB 的输出送出去
END_ORGANIZATION_BLOCK",
                Points = @"· OB1 的优先级最低,但每个扫描周期都会跑;中断 OB 可以打断它;
· FB 必须先声明实例(VAR 区),再 实例名(参数 := 值) 调用;
· FC 没有实例,直接 ""FC名""(参数 := 值) 调用,输出用 =>;
· 编译下载的标准流程:先编译查错,再下载到设备,最后转至在线;
· 4.4 运行调试:监控表看值、强制表改值、跟踪记录曲线。",
                TiaSteps = @"1) 项目树打开「Main [OB1]」,在 VAR 区声明 FB 实例,在程序里调用;
2) 点「编译」→ 有错误先改,0 错误才下载;
3) 「下载到设备」→ 选 PN/IE 接口 → 扫描到 CPU → 下载;
4) 「转至在线」→ 打开「监控表」加变量看实时值;要强制输出时用「强制表」,调试完务必「取消强制」。",
                Practice = "「编写」页点「OB1 调用」,程序会帮你建 OB1 并写入调用;再点「写入 PLC 并编译」。「演练」页可以单步看每周期结果。",
                Quiz = new[]
                {
                    Q("OB1 的执行特点是?", "只在上电时执行一次", "每个扫描周期执行一次", "只在中断时执行", 1,
                      "OB1 是循环组织块,PLC 循环执行;OB100 才是上电(启动)时执行一次。"),
                    Q("调用 FB 之前必须先做什么?", "先声明一个实例(背景 DB)", "先建 HMI 画面", "先把 FB 删掉", 0,
                      "FB 是有记忆的,必须先在 VAR 区声明实例(如 实例1 : \"FB_启保停\"),再 实例1(...) 调用。")
                }
            },
            new Lesson
            {
                Group = "模块5 FC 函数",
                Title = "模块5 · FC 函数:没有记忆的子程序",
                BookRef = "知识域 · FC/FB 与背景数据",
                Intro = "FC(函数)适合「给输入、算输出」的纯计算或纯逻辑:它没有静态变量,不生成背景 DB,每次调用都从零开始。",
                Code = @"FUNCTION ""FC_换算"" : Void
VAR_INPUT
    脉冲数 : DInt;
END_VAR
VAR_OUTPUT
    长度mm : Real;
END_VAR
VAR_TEMP
    临时 : Real;        // 临时变量,每次调用都清零
END_VAR
BEGIN
    临时 := DINT_TO_REAL(脉冲数);
    长度mm := 临时 * 0.01;      // 每个脉冲 0.01mm
END_FUNCTION;",
                Points = @"· FC 用 FUNCTION ""块名"" : 返回类型 开头,返回 void 时用 END_FUNCTION 收尾;
· FC 只有 VAR_INPUT / VAR_OUTPUT / VAR_IN_OUT / VAR_TEMP,没有静态 VAR 区;
· VAR_TEMP 是临时的,每次调用重新分配,不能用来记住上一次的值;
· 需要计数、定时、边沿这类""记忆""时,应该用 FB,不要在 FC 里硬塞;
· FC 的接口参数:Input 由调用者给值,Output 由被调用者算出来,InOut 传引用可读可写。",
                TiaSteps = @"1) 项目树 →「添加新块」→ 函数(FC),语言选 SCL,命名 FC_换算;
2) 在接口区填 Input:脉冲数 DInt;Output:长度mm Real;Temp:临时 Real;
3) BEGIN 之后写换算公式,编译;
4) 打开 FC 可以随时看「接口」「程序」两个页签,接口就是调用时要填的参数。",
                Practice = "「编写」页把块类型选成「FC 函数」再生成;「演练」页能直接跑 FC 里的逻辑。",
                Quiz = new[]
                {
                    Q("FC 能不能用静态变量记住上一次的值?", "能,写在 VAR 区", "不能,FC 没有静态区", "只能靠 VAR_TEMP 记住", 1,
                      "FC 没有实例和背景 DB,值不会跨调用保留;要记忆就改用 FB。"),
                    Q("VAR_TEMP 里的变量什么时候清零?", "PLC 断电时才清零", "每次调用 FC/FB 时重新分配", "永远不清零", 1,
                      "临时变量在每个扫描周期(每次调用)都会重新分配,上电初值不可依赖。")
                }
            },
            new Lesson
            {
                Group = "模块5 FC 函数",
                Title = "模块5 · FC 的调用与复用",
                BookRef = "知识域 · FC 调用与复用",
                Intro = "FC 写好后可以在 OB1、FB 或另一个 FC 里反复调用,同一段逻辑给不同参数就能管不同工位。",
                Code = @"// 在 OB1(或别的块)里调用 FC
""FC_换算""(脉冲数 := 脉冲计数, 长度mm => 实际长度);

// 同一个 FC 再调用一次,互不影响
""FC_换算""(脉冲数 := 计数A, 长度mm => 长度A);",
                Points = @"· 调用写法:""块名""(参数 := 值),块名带双引号;
· 输出参数用 => 接出来,Input 用 := 传进去,InOut 也用 :=;
· 同一个 FC 多次调用,每次的临时变量各自独立,不会串;
· 参数名就是接口区里的名字,写错了编译会报""参数不存在"";
· 小技巧:把重复的逻辑抽成 FC,OB1 只留""调度"",程序会清楚很多。",
                TiaSteps = @"1) 打开 OB1,在 SCL 程序区写 ""FC_换算""(...);
2) 编译看有没有""参数未知""的报错,对照 FC 的接口区逐个核对;
3) 下载后打开监控表,把 脉冲计数 改成 100,看 实际长度 是否变成 1.0;
4) 需要复用同一段逻辑时,复制调用行、换参数即可。",
                Practice = "「编写」页生成 FC 后点「OB1 调用」,程序会自动给出调用代码;写入并编译通过后可再点「上线检查」。",
                Quiz = new[]
                {
                    Q("调用 FC 时,输出参数用什么符号接出来?", "=>", ":=", "==", 0,
                      "输入用 := 传进去,输出用 => 接出来,这是 SCL 调用的固定写法。"),
                    Q("同一 FC 被调用两次,它的 VAR_TEMP 会怎样?", "两次共用同一份", "每次调用各有一份,互不影响", "第二次会覆盖并保留第一次的值", 1,
                      "临时变量随调用分配和释放,因此两次调用互不干扰。")
                }
            },
            new Lesson
            {
                Group = "模块6 FB 与背景数据",
                Title = "模块6 · FB 与背景数据块",
                BookRef = "知识域 · FC/FB 与背景数据",
                Intro = "FB(功能块)和 FC 的最大区别是「有记忆」:FB 的静态变量存在背景 DB 里,所以能做自锁、计数、定时。",
                Code = @"FUNCTION_BLOCK ""FB_启保停""
VAR_INPUT
    启动 : Bool;
    停止 : Bool;
END_VAR
VAR_OUTPUT
    电机 : Bool;
END_VAR
BEGIN
    电机 := (启动 OR 电机) AND NOT 停止;   // 自锁
END_FUNCTION_BLOCK",
                Points = @"· FB 用 FUNCTION_BLOCK 开头,END_FUNCTION_BLOCK 收尾,可以有 VAR(静态)区;
· 每个 FB 实例对应一个背景 DB,静态变量的值就存在那个 DB 里;
· 调用时先在 VAR 区声明实例:实例1 : ""FB_启保停"";,再 实例1(启动 := ..., 停止 := ...) 调用;
· 同一个 FB 可以建多个背景 DB(如 1 号电机、2 号电机各自独立);
· 静态变量不能声明在 VAR_TEMP 里,否则每次调用都会丢状态。",
                TiaSteps = @"1) 项目树 →「添加新块」→ 功能块(FB),语言 SCL,命名 FB_启保停;
2) 写自锁逻辑,编译;
3) 在 OB1 里声明实例并调用,博途会自动生成背景 DB(如 FB_启保停_DB);
4) 打开那个背景 DB 的「在线监控」,能看到 电机 的状态被保存下来。",
                Practice = "「编写」页默认生成 FB;点「OB1 调用」会帮你建 OB1 并写入实例调用;「演练」页能看到自锁保持。",
                Quiz = new[]
                {
                    Q("FB 的静态变量存在哪里?", "FC 的临时区", "背景数据块 DB", "PLC 的输入映像区", 1,
                      "FB 的 VAR 区变量存在它的背景 DB 里,所以断电保持、多次调用互不影响。"),
                    Q("同一个 FB 要控制两台电机,应该怎么做?", "建两个背景 DB,各自调用一次", "只建一个背景 DB 就够了", "把 FB 复制两份改代码", 0,
                      "一个 FB + 两个背景 DB(两个实例)就能让两台电机各自记住自己的状态。")
                }
            },
            new Lesson
            {
                Group = "模块6 FB 与背景数据",
                Title = "模块6 · 正反转互锁 + 定时/边沿实例",
                BookRef = "知识域 · 指令与程序结构",
                Intro = "LAD 里画互锁很直观。SCL 里写法更短,但要记住:定时器(TON)、边沿(R_TRIG)是带记忆的实例,必须放在 FB 的静态区。",
                Code = @"FUNCTION_BLOCK ""FB_正反转""
VAR_INPUT
    正转 : Bool;
    反转 : Bool;
    停止 : Bool;
END_VAR
VAR_OUTPUT
    正转输出 : Bool;
    反转输出 : Bool;
END_VAR
VAR
    延时 : TON;          // 静态实例,跨扫描周期记住计时
    上升沿 : R_TRIG;     // 上升沿实例
END_VAR
BEGIN
    延时(IN := 正转 OR 反转, PT := T#2S);
    正转输出 := 正转 AND NOT 反转 AND NOT 停止 AND 延时.Q;
    反转输出 := 反转 AND NOT 正转 AND NOT 停止 AND 延时.Q;
END_FUNCTION_BLOCK",
                Points = @"· 两行里都把对方取反,就是软件互锁,避免正反转同时接通;
· TON 的 IN 为 TRUE 满 PT 后 Q 才为 TRUE,IN 断开立即复位;
· R_TRIG 只在信号 0→1 的那个周期输出一次,按钮计数必须用它;
· 定时器/边沿声明在 VAR(静态)区,放在 VAR_TEMP 会每周期重新生成,永远不输出;
· LAD 与这里的 SCL 是一一对应的:串联=AND、并联=OR、常闭=NOT。",
                TiaSteps = @"1) 在 FB 里写完互锁逻辑,编译;
2) 在 OB1 调用并下载,打开监控表把 正转/反转 置 1 测试;
3) 同时给正转和反转,观察两个输出都不动(互锁生效);
4) 想直观对照,可在博途里再建一个 LAD 块,把同样逻辑画一遍。",
                Practice = "「演练」页自带三档选择与正反转示例;也可以点「自己写」把这段粘进去跑。",
                Quiz = new[]
                {
                    Q("定时器 TON 应该声明在哪个区?", "VAR_TEMP", "VAR(静态区)", "VAR_INPUT", 1,
                      "TON 需要跨扫描周期记住计时值和状态,必须放在静态区;放临时区每个周期都会新建一个实例。"),
                    Q("R_TRIG 的作用是?", "每个周期都把信号取反", "只在信号上升沿那一个周期输出一次", "把长信号变成长输出", 1,
                      "R_TRIG 检测 0→1 的瞬间,Q 只保持一个扫描周期,适合按钮计数/单次触发。")
                }
            },
            new Lesson
            {
                Group = "模块7 中断与优先级",
                Title = "模块7 · 中断组织块的类型与优先级",
                BookRef = "知识域 · 中断与优先级",
                Intro = "中断组织块(OB)能在特定时刻打断 OB1,执行完再回到主程序。常用的是 4 类中断,优先级数字越大越高。",
                Code = @"ORGANIZATION_BLOCK ""CyclicInterrupt10ms""
BEGIN
    // 每 10ms 执行一次:采样、计数、快速处理
    采样计数 := 采样计数 + 1;
END_ORGANIZATION_BLOCK",
                Points = @"· 启动 OB100:上电时执行一次;
· 时间中断 OB10~17:到设定的日期/时刻执行;
· 延时中断 OB20~23:用 SR 指令启动,延时到期后执行;
· 循环中断 OB30~38:固定周期执行(如 10ms、100ms);
· 硬件中断 OB40~47:输入点信号变化时触发;
· 优先级 1~16,数字越大越高,高优先级 OB 可以打断低优先级 OB1。",
                TiaSteps = @"1) 项目树 →「添加新块」→ 组织块(OB),选类型「循环中断」;
2) 在属性里设周期(如 10ms),确定后会生成对应编号的 OB(如 OB30);
3) 在 OB 里写要周期性执行的内容,编译下载;
4) 再用监控表看计数是否按周期递增。",
                Practice = "「编写」页块类型选「OB 循环中断」,AI 会按 SCL 语法生成一个循环 OB;写入后用「上线检查」确认块已在项目里。",
                Quiz = new[]
                {
                    Q("下面哪个是循环中断组织块?", "OB100", "OB30", "OB40", 1,
                      "OB30~38 是循环中断;OB100 是启动,OB40~47 是硬件中断。"),
                    Q("中断 OB 与 OB1 的关系是?", "中断 OB 优先级更高,可以打断 OB1", "两者优先级相同", "OB1 可以打断中断 OB", 0,
                      "OB1 优先级最低;中断 OB 到来时可以暂停 OB1,执行完再返回。")
                }
            },
            new Lesson
            {
                Group = "模块7 中断与优先级",
                Title = "模块7 · 启动 OB 与中断的执行规则",
                BookRef = "知识域 · 中断与优先级",
                Intro = "启动 OB(OB100)只在上电时跑一次,常用来给变量赋初值;中断里要尽量短,别做长时间运算或等待。",
                Code = @"ORGANIZATION_BLOCK ""Startup""
BEGIN
    初值 := 100;
    已启动 := TRUE;
END_ORGANIZATION_BLOCK",
                Points = @"· OB100 上电执行一次,之后不再执行,适合初始化配方/参数;
· 循环中断按固定周期跑,不受 OB1 扫描时间影响;
· 中断里不能做长耗时操作,否则会拖慢整个系统;
· 同一优先级的中断不能互相打断,高优先级可以打断低优先级;
· 中断 OB 里也能调用 FB,但实例(背景 DB)要固定在静态区,不要在中断里临时新建;",
                TiaSteps = @"1) 添加组织块「启动」,生成 OB100,写上初始化代码;
2) 添加「循环中断」OB,设好周期并写处理逻辑;
3) 下载后重新上电,用监控表确认初值只在上电时出现;
4) 观察循环中断里的计数在一个固定时间内增加了多少次,验证周期。",
                Practice = "「编写」页块类型选「OB 启动(OB100)」;上线检查会提示 OB 块不需要再走「OB1 调用」。",
                Quiz = new[]
                {
                    Q("OB100 什么时候执行?", "每个扫描周期都执行", "上电启动时执行一次", "按下停止按钮时执行", 1,
                      "OB100 是启动组织块,只在 PLC 从 STOP 转到 RUN 时执行一次。"),
                    Q("循环中断里最不应该做什么?", "给变量赋值", "做耗时很长的循环运算", "读取输入", 1,
                      "中断执行期间会暂停主程序,耗时操作会拖慢整个扫描周期,应尽量短小。")
                }
            },
            new Lesson
            {
                Group = "模块8 HMI 组态",
                Title = "模块8 · KTP700 触摸屏组态",
                BookRef = "知识域 · HMI 组态",
                Intro = "HMI(人机界面)负责显示和操作:按钮、指示灯、数值输入都在屏上。HMI 和 PLC 通过变量交换数据,逻辑仍然放在 PLC 程序里。",
                Code = @"// HMI 与 PLC 交换的数据建议放在 M 区或全局 DB
// 例:画面按钮置位 ""DB_HMI"".启动按钮,PLC 程序里读它
电机 := ""DB_HMI"".启动按钮 AND NOT ""DB_HMI"".停止按钮;",
                Points = @"· 常见用 KTP700 Basic(精简面板),组态在博途的「HMI」设备里做;
· HMI 变量要绑定到一个 PLC 变量(或 DB 变量),按钮写、指示灯读;
· 按钮事件常用「置位/复位」,不要指望 HMI 自己算逻辑;
· 画面切换用「画面」按钮+区域指针,报警用「报警视图」;
· HMI 下载和 PLC 下载是两条独立通道,改画面只下 HMI、改程序只下 PLC。",
                TiaSteps = @"1) 「添加新设备」→ HMI → SIMATIC 精简面板 → KTP700 Basic;
2) 在「连接」里选已组态的 CPU,PN/IE 连接;
3) HMI 变量表里新建变量,地址指向 PLC 的 M 区或 DB(如 DB_HMI.启动按钮);
4) 画面上放按钮(事件:置位 启动按钮)、指示灯(动画:按变量显示颜色)、IO 域(显示数值);
5) 编译 HMI → 下载到面板或用 HMI 仿真。",
                Practice = "本软件不直接做 HMI 画面,但可以在「编写」页「问 AI」:让它按你的功能列出 HMI 变量表、按钮事件和画面结构。",
                Quiz = new[]
                {
                    Q("HMI 上的按钮和 PLC 的关系是?", "按钮直接改 PLC 变量,逻辑仍在 PLC 里", "按钮自己执行控制逻辑", "HMI 和 PLC 不需要变量", 0,
                      "HMI 只是读写 PLC 变量,联锁、定时等逻辑必须写在 PLC 程序里。"),
                    Q("只改了触摸屏画面,一般需要下载什么?", "只下载 HMI", "只下载 PLC", "必须重新安装博途", 0,
                      "HMI 与 PLC 是独立设备,改画面只下载 HMI;改程序才下载 PLC。")
                }
            },
            new Lesson
            {
                Group = "模块9 调试与工程实践",
                Title = "调试 · 监控表、强制与跟踪",
                BookRef = "知识域 · 调试与工程实践",
                Intro = "程序下载后要会看:监控表看实时值,强制表改输入/输出,跟踪记录曲线。调试的第一原则是「先离线改、再下载」。",
                Code = @"// 调试前先把关键变量聚集到一个 DB,方便监控
DATA_BLOCK ""DB_调试""
VERSION : 0.1
   STRUCT
      启动次数 : DInt;
      当前工位 : Int;
      故障代码 : Int;
   END_STRUCT;
BEGIN
END_DATA_BLOCK",
                Points = @"· 监控表:按变量/地址看实时值,可改非保持变量做测试;
· 强制表:强行给 I/Q 赋值,慎用,调试完一定「取消强制」;
· 跟踪:把变量加到跟踪记录,看随时间变化的曲线;
· 改程序前先「转至离线」,否则下载会覆盖在线修改;
· 调试完记得保存项目并归档备份,每个阶段结束都要归档。",
                TiaSteps = @"1) 下载后「转至在线」,打开「监控表」把关键变量加进去;
2) 需要模拟按钮时,在监控表里改对应变量(或用强制表强制 I 点);
3) 观察输出是否按逻辑变化,不符就回程序里查条件;
4) 调试结束「取消强制」→「转至离线」→ 保存归档。",
                Practice = "「日志」页会记录每次写入/编译的详细结果;「上线检查」会把「下载到真机、在线监控、强制」标成需人工确认。",
                Quiz = new[]
                {
                    Q("调试时用强制表最需要注意什么?", "强制后不用管", "调试结束必须取消强制", "强制只影响 HMI", 1,
                      "强制会绕过程序逻辑,忘记取消可能造成设备误动作,调试完一定要取消。"),
                    Q("下载程序前通常应该先做什么?", "先转至离线", "先关机", "先删除项目", 0,
                      "在线修改后再下载容易冲突,先转至离线能避免把在线改动覆盖掉。")
                }
            },
            new Lesson
            {
                Group = "模块9 调试与工程实践",
                Title = "新手最常犯的错(思考与练习)",
                BookRef = "知识域 · 调试与工程实践",
                Intro = "导入失败或编译报错,九成是下面这几条。写完先点一次「上线检查」,能提前抓到大部分问题。",
                Code = @"// 下面几行是错的,对照看错在哪
IF 启动 THEN          // 缺少 END_IF
    电机 = TRUE        // 用 = 赋值、还漏了分号
END_IF                // 这一行也漏了分号",
                Points = @"· 漏写 END_IF / END_CASE / END_VAR / END_FUNCTION_BLOCK;
· 赋值写成 = ,应该用 := ;比较才用 =;
· 语句末尾漏分号;
· 变量没声明就直接用,或大小写/拼写和声明不一致;
· TON、R_TRIG 声明在 VAR_TEMP 里,导致状态丢失;
· 块名和项目里已有的块重复,导入时直接失败;
· 中文注释保存成 ANSI 编码,TIA 导入会报一堆语法错误(要 UTF-8 带 BOM,本软件已自动处理)。",
                TiaSteps = @"1) 编译窗口里双击错误,会跳到出错的那一行;
2) 先修「语法类」错误(缺分号/缺 END),再修「类型类」错误(类型不匹配);
3) 若报""块已存在"",先在项目树里删掉同名旧块再导入;
4) 改完重新编译,直到 0 错误再下载。",
                Practice = "「编写」页点「上线检查」逐条看「→ 怎么改」;能让 AI 修的,直接点「让 AI 按检查结果改代码」。",
                Quiz = new[]
                {
                    Q("编译报「参数不存在」,最可能的原因是?", "块名拼错", "调用时参数名和接口区不一致", "没装 PLC", 1,
                      "调用里写的参数名必须和 FC/FB 接口区的名字完全一致,多一个字都会报这个错。"),
                    Q("中文注释导入后变乱码/报语法错误,通常是什么问题?", "PLC 型号不对", "文件编码不是 UTF-8 带 BOM", "变量名太长", 1,
                      "TIA 读外部源时按编码解析,没有 BOM 的 UTF-8 会被当成 ANSI,中文注释就会破坏语法。")
                }
            }
        };

        private int _exampleIndex;

        private bool _generating;

        public MainWindow()
        {
            InitializeComponent();
            InitializeLadderTagCopy();

            WriteAttachmentsList.ItemsSource = _writeAttachments;
            LadderAttachmentsList.ItemsSource = _ladderAttachments;
            AgentAttachmentsList.ItemsSource = _agentAttachments;

            BuildLadderPalette();
            LadderEditorCanvas.ProgramChanged += LadderEditor_ProgramChanged;

            // 生成过程中按 Esc 可以停止当前 AI 请求
            PreviewKeyDown += OnPreviewKeyDownForCancel;

            // 标题带出版本号,用户能直接看到装的是哪一版
            System.Version version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            if (version != null)
            {
                Title = "LogicVerse 逻域 v" + version.ToString(3) + " · 西门子 TIA Portal V15.1~V21";
            }

            // 高分屏缩放下,1200x920 可能超出可用工作区,先收缩到屏幕内
            double workWidth = SystemParameters.WorkArea.Width;
            double workHeight = SystemParameters.WorkArea.Height;
            MinWidth = Math.Min(MinWidth, workWidth);
            MinHeight = Math.Min(MinHeight, workHeight);
            Width = Math.Min(Width, workWidth);
            Height = Math.Min(Height, workHeight);

            Loaded += MainWindow_Loaded;
        }

        /// <summary>生成中按 Esc 停止当前 AI 请求;梯形图全屏时按 Esc 退出全屏。</summary>
        private void OnPreviewKeyDownForCancel(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Escape)
            {
                return;
            }

            if (_generating)
            {
                LlmClient.CancelActiveRequest();
                SetHint("正在停止生成…");
                e.Handled = true;
                return;
            }

            if (_ladderFullscreen)
            {
                ExitLadderFullscreen();
                e.Handled = true;
            }
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= MainWindow_Loaded;

            ShowPage(PageProject);

            LoadLessons();
            UpdateTutorHint();
            PageSim.ReloadRequested += () => PageSim.SetSource(GetTutorCode(), true);

            _settings = SettingsStore.Load();
            ApplyPlatformUi();
            RefreshEnvironment();
            LoadAgentElevation();
            LoadApiBalance();
            InitializeAgentSessions();
            ShowAiChatEmpty();
            ShowTutorEmpty();

            if (!_settings.IsConfigured)
            {
                // 首次运行:先引导填写自己的 AI 接口
                if (!ShowSettings(true))
                {
                    SetHint("还没有配置 AI 接口。你仍然可以在下方预览框里手写 SCL 并写入 PLC。");
                }
            }

            // 启动时自动看一眼博途里有没有已打开的项目,有就把路径填好,省得手动选
            TryAutoFillProject(false, false);
        }

        /// <summary>顶部导航切换:按 Tag 选择对应页面。</summary>
        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            FrameworkElement nav = sender as FrameworkElement;
            if (nav == null || PageProject == null)
            {
                // 初始化阶段 RadioButton 的 IsChecked 也会触发,此时控件还没建好
                return;
            }

            string tag = nav.Tag as string;
            if (tag == "Write")
            {
                ShowPage(PageWrite);
            }
            else if (tag == "Agent")
            {
                RefreshAgentStatus();
                ShowPage(PageAgent);
            }
            else if (tag == "Ladder")
            {
                ShowPage(PageLadder);
            }
            else if (tag == "Learn")
            {
                ShowPage(PageLearn);
            }
            else if (tag == "Tutor")
            {
                SyncTutorCode();
                ShowPage(PageTutor);
            }
            else if (tag == "Sim")
            {
                PageSim.SetSource(GetTutorCode(), false);
                ShowPage(PageSim);
            }
            else if (tag == "Setup")
            {
                RefreshSetupPage();
                ShowPage(PageSetup);
            }
            else if (tag == "Log")
            {
                ShowPage(PageLog);
            }
            else
            {
                ShowPage(PageProject);
            }
        }

        /// <summary>把编写页的代码同步到陪学页左侧,方便边看代码边看讲解。
        /// force=true 用于生成/自动修正后强制覆盖;否则用户正在自己写练习时会保留其代码。</summary>
        private void SyncTutorCode(bool force = false)
        {
            if (TutorCodeBox == null || SclPreviewBox == null)
            {
                return;
            }

            string code = SclPreviewBox.Text;
            string current = TutorCodeBox.Text;
            bool untouched = string.IsNullOrWhiteSpace(current)
                || current == _lastTutorCode
                || IsExerciseTemplate(current);
            if (!force && !untouched)
            {
                // 左侧被用户改过(例如正在做练习),不要覆盖
                return;
            }

            _lastTutorCode = code;
            TutorCodeBox.Text = code;
            TutorCodeBox.ScrollToHome();
            UpdateTutorHint();
        }

        /// <summary>左侧代码框的文字变化:切换占位提示,并记住用户改过。</summary>
        private void TutorCodeBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateTutorHint();
        }

        private void UpdateTutorHint()
        {
            if (TutorCodeHint == null || TutorCodeBox == null)
            {
                return;
            }

            TutorCodeHint.Visibility = string.IsNullOrEmpty(TutorCodeBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        /// <summary>陪学页实际使用的代码:优先左侧编辑区(学员可能改过),为空再取编写页。</summary>
        private string GetTutorCode()
        {
            if (TutorCodeBox != null && !string.IsNullOrWhiteSpace(TutorCodeBox.Text))
            {
                return TutorCodeBox.Text;
            }

            return SclPreviewBox.Text;
        }

        private static string _tutorContext;

        /// <summary>
        /// 把通用 PLC 知识库、行业场景,以及全部课程的知识点、博途步骤和自测题
        /// 拼成一段上下文,随每次提问一起送给陪学 AI,让它按通用知识回答和出题。
        /// </summary>
        private static string BuildTutorContext()
        {
            if (_tutorContext != null)
            {
                return _tutorContext;
            }

            StringBuilder b = new StringBuilder();
            b.AppendLine("PLC 通用知识库(S7-1200 / S7-1500 + 行业场景)");
            b.AppendLine(TutorKnowledge.General);
            b.AppendLine(TutorKnowledge.Industries);
            b.AppendLine("以下为逐节展开的知识点、博途步骤和自测题:");
            foreach (Lesson lesson in Lessons)
            {
                b.AppendLine();
                b.AppendLine("【" + lesson.Group + "】" + lesson.Title
                    + (string.IsNullOrEmpty(lesson.BookRef) ? ")" : "(" + lesson.BookRef + ")"));
                if (!string.IsNullOrWhiteSpace(lesson.Intro))
                {
                    b.AppendLine("讲解:" + lesson.Intro);
                }
                if (!string.IsNullOrWhiteSpace(lesson.Points))
                {
                    b.AppendLine("知识点:" + lesson.Points);
                }
                if (!string.IsNullOrWhiteSpace(lesson.TiaSteps))
                {
                    b.AppendLine("博途操作步骤:" + lesson.TiaSteps);
                }
                if (!string.IsNullOrWhiteSpace(lesson.Practice))
                {
                    b.AppendLine("本软件练习:" + lesson.Practice);
                }

                QuizItem[] quiz = lesson.Quiz;
                if (quiz == null)
                {
                    continue;
                }

                for (int i = 0; i < quiz.Length; i++)
                {
                    QuizItem q = quiz[i];
                    if (q == null || q.Options == null || q.Options.Length == 0)
                    {
                        continue;
                    }

                    b.Append("自测题" + (i + 1) + ":" + q.Question + " 选项:");
                    for (int j = 0; j < q.Options.Length; j++)
                    {
                        b.Append((char)('A' + j) + "." + q.Options[j]);
                        if (j < q.Options.Length - 1)
                        {
                            b.Append(" / ");
                        }
                    }

                    if (q.Answer >= 0 && q.Answer < q.Options.Length)
                    {
                        b.Append(" 正确答案:" + q.Options[q.Answer]);
                    }
                    b.AppendLine();
                    if (!string.IsNullOrWhiteSpace(q.Explain))
                    {
                        b.AppendLine("  解析:" + q.Explain);
                    }
                }
            }

            _tutorContext = b.ToString();
            return _tutorContext;
        }

        /// <summary>填充入门页的课程列表,默认显示第一课。</summary>
        private void LoadLessons()
        {
            if (LessonList == null)
            {
                return;
            }

            // 左栏按知识模块分组(基础篇 / 模块1~模块9)
            ListCollectionView view = (ListCollectionView)CollectionViewSource.GetDefaultView(Lessons);
            if (view.GroupDescriptions.Count == 0)
            {
                view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));
            }

            LessonList.ItemsSource = view;
            LessonList.SelectedIndex = 0;
        }

        private void LessonList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            Lesson lesson = LessonList.SelectedItem as Lesson;
            if (lesson == null)
            {
                return;
            }

            LessonTitle.Text = lesson.Title;
            LessonBookRef.Text = lesson.BookRef ?? string.Empty;
            LessonBookRef.Visibility = string.IsNullOrEmpty(lesson.BookRef)
                ? Visibility.Collapsed
                : Visibility.Visible;
            LessonIntro.Text = lesson.Intro;
            LessonCodeBox.Text = lesson.Code;
            LessonPoints.Text = lesson.Points;
            LessonTiaSteps.Text = lesson.TiaSteps ?? string.Empty;
            LessonPractice.Text = lesson.Practice ?? string.Empty;
            BuildQuiz(lesson);
        }

        /// <summary>按当前课重建自测题(每题一个单选组)。</summary>
        private void BuildQuiz(Lesson lesson)
        {
            _quizRadios.Clear();
            LessonQuizPanel.Children.Clear();
            LessonQuizResult.Text = string.Empty;
            LessonQuizResult.Foreground = new SolidColorBrush(Color.FromRgb(0x3A, 0x40, 0x49));

            if (lesson == null || lesson.Quiz == null || lesson.Quiz.Length == 0)
            {
                return;
            }

            for (int i = 0; i < lesson.Quiz.Length; i++)
            {
                QuizItem item = lesson.Quiz[i];
                StackPanel block = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };

                TextBlock question = new TextBlock
                {
                    Text = (i + 1) + ". " + item.Question,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x23, 0x28))
                };
                block.Children.Add(question);

                for (int j = 0; j < item.Options.Length; j++)
                {
                    RadioButton option = new RadioButton
                    {
                        GroupName = "Quiz" + i,
                        Content = (char)('A' + j) + ". " + item.Options[j],
                        Tag = i + "|" + j,
                        FontSize = 12.5,
                        Margin = new Thickness(0, 5, 0, 0),
                        Foreground = new SolidColorBrush(Color.FromRgb(0x3A, 0x40, 0x49))
                    };
                    block.Children.Add(option);
                    _quizRadios.Add(option);
                }

                LessonQuizPanel.Children.Add(block);
            }
        }

        /// <summary>第 index 题选中的选项号,没选返回 -1。</summary>
        private int GetQuizChoice(int index)
        {
            string prefix = index + "|";
            foreach (RadioButton radio in _quizRadios)
            {
                if (radio.IsChecked == true && radio.Tag is string tag && tag.StartsWith(prefix))
                {
                    return int.Parse(tag.Substring(prefix.Length));
                }
            }

            return -1;
        }

        private void QuizScoreButton_Click(object sender, RoutedEventArgs e)
        {
            Lesson lesson = LessonList.SelectedItem as Lesson;
            if (lesson == null || lesson.Quiz == null || lesson.Quiz.Length == 0)
            {
                return;
            }

            int correct = 0;
            StringBuilder report = new StringBuilder();
            for (int i = 0; i < lesson.Quiz.Length; i++)
            {
                QuizItem item = lesson.Quiz[i];
                int chosen = GetQuizChoice(i);
                char right = (char)('A' + item.Answer);

                if (chosen == item.Answer)
                {
                    correct++;
                    report.AppendLine("第 " + (i + 1) + " 题:正确。");
                }
                else if (chosen < 0)
                {
                    report.AppendLine("第 " + (i + 1) + " 题:还没选,正确答案是 " + right + "。");
                }
                else
                {
                    report.AppendLine("第 " + (i + 1) + " 题:选错了,你选 " + (char)('A' + chosen)
                        + ",正确答案是 " + right + "。");
                }

                report.AppendLine("    解析:" + item.Explain);
            }

            bool allRight = correct == lesson.Quiz.Length;
            LessonQuizResult.Text = "得分 " + correct + " / " + lesson.Quiz.Length + "\n" + report.ToString().TrimEnd();
            LessonQuizResult.Foreground = new SolidColorBrush(
                allRight ? Color.FromRgb(0x1A, 0x7F, 0x37) : Color.FromRgb(0xB3, 0x59, 0x00));
        }

        private void QuizRevealButton_Click(object sender, RoutedEventArgs e)
        {
            Lesson lesson = LessonList.SelectedItem as Lesson;
            if (lesson == null || lesson.Quiz == null || lesson.Quiz.Length == 0)
            {
                return;
            }

            StringBuilder report = new StringBuilder();
            for (int i = 0; i < lesson.Quiz.Length; i++)
            {
                QuizItem item = lesson.Quiz[i];
                report.AppendLine("第 " + (i + 1) + " 题:正确答案 " + (char)('A' + item.Answer)
                    + "(" + item.Options[item.Answer] + ")。");
                report.AppendLine("    解析:" + item.Explain);
            }

            LessonQuizResult.Text = report.ToString().TrimEnd();
            LessonQuizResult.Foreground = new SolidColorBrush(Color.FromRgb(0x3A, 0x40, 0x49));
        }

        /// <summary>切换页面:其余页面立即隐藏,目标页淡入并轻微上移。</summary>
        private void ShowPage(FrameworkElement target)
        {
            // 离开梯形图页时先退出它的全屏查看,导航栏等界面才会恢复
            if (target != PageLadder)
            {
                ExitLadderFullscreen();
            }

            FrameworkElement[] pages = { PageProject, PageWrite, PageAgent, PageLadder, PageLearn, PageTutor, PageSim, PageSetup, PageLog };
            foreach (FrameworkElement page in pages)
            {
                if (page != null && page != target)
                {
                    page.Visibility = Visibility.Collapsed;
                }
            }

            target.Visibility = Visibility.Visible;
            target.Opacity = 0;

            TranslateTransform translate = new TranslateTransform(0, 10);
            target.RenderTransform = translate;

            CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            target.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            translate.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        }

        private void RefreshEnvironment()
        {
            bool available = PublicApiLocator.IsAvailable;

            // 「AI 安装」只在环境不完整、无法直连博途时出现
            NavSetup.Visibility = available ? Visibility.Collapsed : Visibility.Visible;

            if (available)
            {
                if (NavSetup.IsChecked == true)
                {
                    // 刚补好环境:自动切回「项目」页
                    NavProject.IsChecked = true;
                }

                EnvBanner.Visibility = Visibility.Collapsed;
                ConnectButton.IsEnabled = true;
                AutoDetectButton.IsEnabled = true;
                NewProjectButton.IsEnabled = true;
            }
            else
            {
                // 没有 Openness 也能用:自动降级成"离线模式",只是不能往博途项目里写
                EnvBannerText.Text = "离线模式 —— " + PublicApiLocator.ErrorMessage + Environment.NewLine +
                                     Environment.NewLine +
                                     "仍然可以正常使用:入门课、生成并修改 SCL、陪学讲解、演练、问 AI;" +
                                     "生成的代码点「复制代码」,粘贴到博途的 SCL 编辑器即可。" + Environment.NewLine +
                                     "打开/新建项目、写入编译、变量表、OB1 调用需要博途 + Openness 组件;" +
                                     "导航栏的「AI 安装」里有诊断、补齐步骤和 AI 安装问答。";
                EnvBanner.Visibility = Visibility.Visible;
                ConnectButton.IsEnabled = false;
                AutoDetectButton.IsEnabled = false;
                NewProjectButton.IsEnabled = false;
                ExecuteButton.IsEnabled = false;
                TagTableButton.IsEnabled = false;
                Ob1Button.IsEnabled = false;
                LadderTagTableButton.IsEnabled = false;
            }

            RefreshSetupPage();

            SettingsButton.ToolTip = _settings.IsConfigured
                ? "当前接口:" + _settings.BaseUrl + " / " + _settings.Model
                : "尚未配置 AI 接口,点击填写";
        }



        private bool ShowSettings(bool firstRun)
        {
            SettingsWindow window = new SettingsWindow(_settings, firstRun) { Owner = this };
            if (window.ShowDialog() != true || window.Result == null)
            {
                return false;
            }

            _settings = window.Result;
            RefreshEnvironment();
            LoadApiBalance();
            SetHint("AI 接口已保存,可以开始生成 SCL 了。");
            return true;
        }

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            ShowSettings(false);
        }

        private void SetHint(string text)
        {
            ResultText.Text = text;
        }

        private void Log(string message)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => Log(message));
                return;
            }

            LogBox.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message + Environment.NewLine);
            LogBox.ScrollToEnd();
        }

        private void ExampleButton_Click(object sender, RoutedEventArgs e)
        {
            PromptBox.Text = Examples[_exampleIndex % Examples.Length];
            _exampleIndex++;
            PromptBox.Focus();
            PromptBox.CaretIndex = PromptBox.Text.Length;
        }

        private void WriteAttachButton_Click(object sender, RoutedEventArgs e)
        {
            AddAttachments(_writeAttachments, WriteAttachmentsList, WriteAttachHint);
        }

        private void LadderAttachButton_Click(object sender, RoutedEventArgs e)
        {
            AddAttachments(_ladderAttachments, LadderAttachmentsList, LadderAttachHint);
        }

        private void AgentAttachButton_Click(object sender, RoutedEventArgs e)
        {
            AddAttachments(_agentAttachments, AgentAttachmentsList, AgentAttachHint);
        }

        /// <summary>选图片或 PDF,立即读出缩略图;PDF 只取前几页,避免一次塞太多图。</summary>
        private void AddAttachments(ObservableCollection<PromptAttachment> target, ItemsControl list, TextBlock hint)
        {
            OpenFileDialog dialog = new OpenFileDialog
            {
                Multiselect = true,
                Filter = AttachmentSupport.FileFilter,
                Title = "选择接线图、设备照片或图纸 PDF"
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            int skipped = 0;
            foreach (string filePath in dialog.FileNames)
            {
                if (target.Count >= AttachmentSupport.MaxAttachments)
                {
                    skipped++;
                    continue;
                }

                if (target.Any(a => string.Equals(a.FilePath, filePath, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                try
                {
                    target.Add(AttachmentSupport.Create(filePath));
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "读取 " + Path.GetFileName(filePath) + " 失败:" + ex.Message,
                        "附件", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }

            RefreshAttachmentHint(target, list, hint, skipped);
        }

        private void RemoveAttachment_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            PromptAttachment item = button == null ? null : button.Tag as PromptAttachment;
            if (item == null)
            {
                return;
            }

            if (_writeAttachments.Contains(item))
            {
                _writeAttachments.Remove(item);
                RefreshAttachmentHint(_writeAttachments, WriteAttachmentsList, WriteAttachHint, 0);
            }
            else if (_ladderAttachments.Contains(item))
            {
                _ladderAttachments.Remove(item);
                RefreshAttachmentHint(_ladderAttachments, LadderAttachmentsList, LadderAttachHint, 0);
            }
        }

        private static void RefreshAttachmentHint(ObservableCollection<PromptAttachment> target, ItemsControl list,
            TextBlock hint, int skipped)
        {
            list.Visibility = target.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (target.Count == 0)
            {
                hint.Text = "可以把接线图、设备照片、图纸 PDF 一起发给 AI";
                return;
            }

            hint.Text = "已选 " + target.Count + " 个附件"
                        + (skipped > 0 ? "(最多 " + AttachmentSupport.MaxAttachments + " 个,其余已忽略)" : string.Empty)
                        + ";发送时会自动压缩,PDF 只取前 " + AttachmentSupport.MaxPdfPages + " 页";
        }

        /// <summary>把界面上的附件转成图像 data URL;必须先在 UI 线程取路径。</summary>
        private static List<string> AttachmentPaths(ObservableCollection<PromptAttachment> attachments)
        {
            return attachments.Select(a => a.FilePath).ToList();
        }

        /// <summary>把预览框里的 SCL 复制到剪贴板:没有 Openness 时用户靠它把代码贴进博途。</summary>
        private void CopyCodeButton_Click(object sender, RoutedEventArgs e)
        {
            string code = SclPreviewBox.Text;
            if (string.IsNullOrWhiteSpace(code))
            {
                SetHint("预览框里还没有代码,先生成或手写一段。");
                return;
            }

            try
            {
                Clipboard.SetText(code);
                SetHint("代码已复制到剪贴板,可以直接粘贴到博途的 SCL 编辑器里。");
            }
            catch (Exception ex)
            {
                Log("错误: 复制到剪贴板失败 - " + ex.Message);
                SetHint("复制失败,可以手动全选预览框里的代码复制。");
            }
        }

        private void AutoDetectButton_Click(object sender, RoutedEventArgs e)
        {
            TryAutoFillProject(true, true);
        }

        /// <summary>
        /// 读取正在运行的博途里当前打开的项目,把路径自动填进输入框。
        /// 只查路径(毫秒级),不建立 Openness 会话,不会把界面卡住。
        /// autoConnect=true 时填好就顺便接入;interactive=false 用于启动时的静默尝试。
        /// </summary>
        private async void TryAutoFillProject(bool interactive, bool autoConnect)
        {
            if (!PublicApiLocator.IsAvailable)
            {
                if (interactive)
                {
                    MessageBox.Show(this, PublicApiLocator.ErrorMessage, "环境不可用",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                return;
            }

            if (_sessionHolder != null && Session.ProjectName.Length > 0)
            {
                if (interactive)
                {
                    SetHint("已经连接着项目「" + Session.ProjectName + "」,不用再检测。");
                }

                return;
            }

            string runningVersion = PublicApiLocator.DetectRunningVersion();
            if (!OpennessRuntime.IsLoaded)
            {
                if (runningVersion.Length == 0)
                {
                    // 没有运行中的博途时不加载 Openness,避免提前把版本锁死
                    if (interactive)
                    {
                        if (PublicApiLocator.IsPortalRunning())
                        {
                            StatusText.Text = "检测到博途正在运行,但读不到版本";
                            SetHint("检测到博途在运行,但读不到它的安装路径(可能需要以管理员身份运行本软件)。" +
                                    "请直接「浏览...」选择项目文件,软件会按工程版本自动匹配对应的博途。");
                        }
                        else
                        {
                            StatusText.Text = "未检测到正在运行的博途";
                            SetHint("请先在博途里打开项目再点自动检测;也可以直接「浏览...」选 .ap15~.ap21," +
                                    "软件会按工程版本自动匹配对应的博途。");
                        }
                    }

                    return;
                }

                if (!PublicApiLocator.SelectVersion(runningVersion))
                {
                    if (interactive)
                    {
                        MessageBox.Show(this,
                            "检测到正在运行的博途 V" + runningVersion + ",但本机没有该版本的 Openness 组件。\n\n" +
                            "请给 V" + runningVersion + " 补装 Openness,或直接用「浏览...」选择项目文件。",
                            "无法自动接管", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }

                    return;
                }
            }
            else if (runningVersion.Length > 0 &&
                     !string.Equals(runningVersion, PublicApiLocator.SelectedVersion, StringComparison.Ordinal))
            {
                if (interactive)
                {
                    MessageBox.Show(this,
                        "正在运行的博途是 V" + runningVersion + ",但软件已经按 V" +
                        PublicApiLocator.SelectedVersion + " 加载了 Openness。\n\n" +
                        "同一个进程不能切换博途版本,请关闭软件后重新打开再检测。",
                        "需要重启软件", MessageBoxButton.OK, MessageBoxImage.Information);
                }

                return;
            }

            AutoDetectButton.IsEnabled = false;
            bool found = false;
            try
            {
                string path = string.Empty;
                string name = string.Empty;
                found = await Task.Run(() => UiSession.TryFindOpenProject(out path, out name, Log));
                if (found)
                {
                    ProjectPathBox.Text = path;
                    StatusText.Text = "检测到博途已打开:" + name + " · 路径已自动填好";
                    SetHint("已自动填好博途当前打开的项目。点「打开项目」接入就行,不会重新打开文件。");
                }
                else if (interactive)
                {
                    StatusText.Text = "未检测到已打开的项目";
                    SetHint("博途里没有打开的项目。先在博途里打开你的项目,或点「浏览...」选 .ap15~.ap21。");
                }
            }
            catch (Exception ex)
            {
                Log("错误: 自动获取项目失败 - " + ex.Message);
                if (interactive)
                {
                    SetHint("自动获取失败:" + ex.Message + " 可以改用「浏览...」手动选择项目。");
                }
            }
            finally
            {
                AutoDetectButton.IsEnabled = PublicApiLocator.IsAvailable;
            }

            if (autoConnect && found)
            {
                await ConnectToProject(ProjectPathBox.Text.Trim());
            }
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dialog = new OpenFileDialog
            {
                Filter = "TIA 项目 (*.ap15;*.ap15_1;*.ap16;*.ap17;*.ap18;*.ap19;*.ap20;*.ap21)|*.ap15;*.ap15_1;*.ap16;*.ap17;*.ap18;*.ap19;*.ap20;*.ap21|所有文件 (*.*)|*.*",
                Title = "选择 TIA Portal 项目"
            };

            if (dialog.ShowDialog(this) == true)
            {
                ProjectPathBox.Text = dialog.FileName;
            }
        }

        private async void ConnectButton_Click(object sender, RoutedEventArgs e)
        {
            string path = ProjectPathBox.Text.Trim();
            if (path.Length == 0)
            {
                MessageBox.Show(this, "请先选择项目文件。", "缺少项目", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!PublicApiLocator.IsAvailable)
            {
                MessageBox.Show(this, PublicApiLocator.ErrorMessage, "环境不可用", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await ConnectToProject(path);
        }

        /// <summary>
        /// 按工程文件版本选择 Openness(必须在程序集加载前调用)。
        /// 已加载了其他版本时进程内无法切换,提示用户重启。
        /// </summary>
        private bool PrepareOpennessForProject(string path)
        {
            string wanted = PublicApiLocator.VersionFromProjectPath(path);
            if (wanted.Length == 0)
            {
                return true;
            }

            if (OpennessRuntime.IsLoaded)
            {
                string loaded = PublicApiLocator.SelectedVersion;
                if (string.Equals(loaded, wanted, StringComparison.Ordinal))
                {
                    return true;
                }

                MessageBox.Show(this,
                    "这个工程是 V" + wanted + " 格式,但软件已经按 V" + loaded + " 加载了 Openness。\n\n" +
                    "同一个进程不能切换博途版本,请关闭软件后重新打开,再连接这个项目。",
                    "需要重启软件", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }

            if (PublicApiLocator.SelectVersion(wanted))
            {
                return true;
            }

            string selected = PublicApiLocator.SelectedVersion;
            if (selected.Length == 0)
            {
                MessageBox.Show(this, PublicApiLocator.ErrorMessage, "环境不可用",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            MessageBoxResult result = MessageBox.Show(this,
                "这个工程是 V" + wanted + " 格式,但本机没有 V" + wanted + " 的 Openness 组件。\n\n" +
                "如果用 V" + selected + " 打开,这个旧版本工程会被升级成新格式,保存后旧版本博途将无法再打开。\n\n" +
                "是否继续?",
                "工程版本不一致", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            return result == MessageBoxResult.OK;
        }

        /// <summary>打开(或接入已经打开的)项目,带忙碌遮罩。</summary>
        private async System.Threading.Tasks.Task ConnectToProject(string path)
        {
            if (!PrepareOpennessForProject(path))
            {
                return;
            }

            ConnectButton.IsEnabled = false;
            AutoDetectButton.IsEnabled = false;
            SetBusy(true, "正在打开项目,首次启动博途可能需要 1 分钟左右...");
            try
            {
                if (_sessionHolder == null)
                {
                    _sessionHolder = new UiSession();
                }

                await Task.Run(() => Session.OpenProject(path, Log));

                RefreshPlcList();
                RefreshOverview();
                RefreshTagTable();
                StatusText.Text = "已连接:" + Session.ProjectName +
                                  (PlcBox.Items.Count > 0 ? " · PLC:" + PlcBox.SelectedItem : " · 未找到 PLC");
                SetHint(PlcBox.Items.Count > 0
                    ? "项目已打开,接下来描述功能并点\"生成 SCL 代码\"。"
                    : "项目已打开,但没有找到 PLC 软件,请检查项目里是否有 S7-1200/1500。");
            }
            catch (Exception ex)
            {
                string reason = ex.Message;
                if (IsDisposedError(ex))
                {
                    DropBrokenSession();
                    reason = "博途连接已经断开了(博途可能被关闭,或项目被关掉)。再点一次\"打开项目\"会自动重新连接。";
                }

                StatusText.Text = "打开失败";
                OverviewCard.Visibility = Visibility.Collapsed;
                TagTableCard.Visibility = Visibility.Collapsed;
                SetHint("打开项目失败:" + reason);
                Log("错误: " + reason);
                MessageBox.Show(this, reason, "打开项目失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                ConnectButton.IsEnabled = PublicApiLocator.IsAvailable;
                AutoDetectButton.IsEnabled = PublicApiLocator.IsAvailable;
                SetBusy(false, null);
            }
        }

        /// <summary>填充 PLC 下拉框,自动选第一个;只有一个时禁用下拉。</summary>
        private void RefreshPlcList()
        {
            PlcBox.Items.Clear();
            foreach (string plc in Session.PlcNames)
            {
                PlcBox.Items.Add(plc);
            }

            if (PlcBox.Items.Count > 0)
            {
                PlcBox.SelectedIndex = 0;
            }

            PlcBox.IsEnabled = PlcBox.Items.Count > 1;
            ListBlocksButton.IsEnabled = PlcBox.Items.Count > 0;
            ExecuteButton.IsEnabled = PlcBox.Items.Count > 0;
            TagTableButton.IsEnabled = PlcBox.Items.Count > 0;
            Ob1Button.IsEnabled = PlcBox.Items.Count > 0;
            LadderTagTableButton.IsEnabled = PlcBox.Items.Count > 0;
        }

        /// <summary>项目概览列表里的一行:把 ProjectBlockInfo 转成界面要显示的字符串。</summary>
        private sealed class OverviewBlockRow
        {
            public string Kind { get; set; }
            public string Name { get; set; }
            public string NumberText { get; set; }
            public string PlcName { get; set; }
            public string Status { get; set; }
            public bool? Consistent { get; set; }
            public string CompileTime { get; set; }
        }

        /// <summary>从博途读设备、程序块和编译状态,填到项目页的"项目概览"。</summary>
        private void RefreshOverview()
        {
            if (_sessionHolder == null)
            {
                OverviewCard.Visibility = Visibility.Collapsed;
                return;
            }

            try
            {
                ProjectOverview overview = Session.GetOverview(Log);
                System.Collections.Generic.List<OverviewBlockRow> rows =
                    new System.Collections.Generic.List<OverviewBlockRow>();
                int compiled = 0;
                foreach (ProjectBlockInfo block in overview.Blocks)
                {
                    if (block.Consistent == true)
                    {
                        compiled++;
                    }

                    rows.Add(new OverviewBlockRow
                    {
                        Kind = block.Kind,
                        Name = block.Name,
                        NumberText = block.Number == 0 ? "-" : block.Number.ToString(),
                        PlcName = block.PlcName,
                        Consistent = block.Consistent,
                        Status = block.Consistent == null
                            ? "读不到"
                            : (block.Consistent.Value ? "已编译" : "有改动未编译"),
                        CompileTime = block.CompileDate.HasValue
                            ? block.CompileDate.Value.ToString("MM-dd HH:mm")
                            : "-"
                    });
                }

                OverviewDeviceList.ItemsSource = overview.Devices;
                OverviewBlockList.ItemsSource = rows;
                OverviewSummaryText.Text = "项目:" + overview.ProjectName + " · " + overview.Devices.Count +
                                           " 个设备 · " + overview.Blocks.Count + " 个程序块(已编译 " + compiled +
                                           " 个) · 读取于 " + overview.LoadedAt.ToString("HH:mm:ss");
                OverviewCard.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                Log("错误: 读取项目概览失败 - " + ex.Message);
                OverviewSummaryText.Text = "读取项目概览失败:" + ex.Message;
                OverviewCard.Visibility = Visibility.Visible;
            }
        }

        private void RefreshOverviewButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshOverviewButton.IsEnabled = false;
            try
            {
                RefreshOverview();
            }
            finally
            {
                RefreshOverviewButton.IsEnabled = true;
            }
        }

        /// <summary>PLC 变量表列表里的一行:把 PlcTagInfo 转成界面字符串。</summary>
        private sealed class TagRow
        {
            public string Table { get; set; }
            public string Name { get; set; }
            public string DataType { get; set; }
            public string Comment { get; set; }
            public string AccessibleText { get; set; }
            public string WritableText { get; set; }
        }

        private List<TagRow> _tagRows = new List<TagRow>();
        private string _tagSummary = string.Empty;

        /// <summary>从博途读取当前 PLC 的全部变量表,只读展示。</summary>
        private void RefreshTagTable()
        {
            if (_sessionHolder == null || !(PlcBox.SelectedItem is string))
            {
                TagTableCard.Visibility = Visibility.Collapsed;
                return;
            }

            string plcName = PlcBox.SelectedItem as string;
            try
            {
                List<PlcTagInfo> tags = Session.ReadTags(plcName, Log);
                List<TagRow> rows = new List<TagRow>(tags.Count);
                foreach (PlcTagInfo tag in tags)
                {
                    rows.Add(new TagRow
                    {
                        Table = tag.Table,
                        Name = tag.Name,
                        DataType = tag.DataType,
                        Comment = tag.Comment,
                        AccessibleText = tag.Accessible.HasValue ? (tag.Accessible.Value ? "是" : "否") : "—",
                        WritableText = tag.Writable.HasValue ? (tag.Writable.Value ? "是" : "否") : "—"
                    });
                }

                HashSet<string> tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (TagRow row in rows)
                {
                    tables.Add(row.Table);
                }

                _tagRows = rows;
                _tagSummary = "当前 PLC:" + plcName + " · " + tables.Count + " 张表 · 共 " + rows.Count + " 个变量";
                TagTableCard.Visibility = Visibility.Visible;
                TagFilterBox.Text = string.Empty;
                ApplyTagFilter();
            }
            catch (Exception ex)
            {
                _tagRows = new List<TagRow>();
                _tagSummary = "读取变量表失败:" + ex.Message;
                TagTableCard.Visibility = Visibility.Visible;
                ApplyTagFilter();
                Log("读取变量表失败:" + ex.Message);
            }
        }

        private void ApplyTagFilter()
        {
            if (TagList == null)
            {
                return;
            }

            string filter = (TagFilterBox.Text ?? string.Empty).Trim();
            List<TagRow> rows = new List<TagRow>();
            foreach (TagRow row in _tagRows)
            {
                if (filter.Length == 0 || Matches(row.Table, filter) || Matches(row.Name, filter)
                    || Matches(row.DataType, filter) || Matches(row.Comment, filter))
                {
                    rows.Add(row);
                }
            }

            TagList.ItemsSource = rows;
            bool empty = _tagRows.Count == 0;
            TagList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            TagsEmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            TagsSummaryText.Text = _tagSummary + (filter.Length > 0
                ? " · 筛选后 " + rows.Count + " 个"
                : string.Empty);
        }

        private static bool Matches(string text, string filter)
        {
            return (text ?? string.Empty).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void RefreshTagsButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshTagsButton.IsEnabled = false;
            try
            {
                RefreshTagTable();
            }
            finally
            {
                RefreshTagsButton.IsEnabled = true;
            }
        }

        private void TagFilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyTagFilter();
        }

        private async void NewProjectButton_Click(object sender, RoutedEventArgs e)
        {
            if (!PublicApiLocator.IsAvailable)
            {
                MessageBox.Show(this, PublicApiLocator.ErrorMessage, "环境不可用", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            NewProjectWindow dialog = new NewProjectWindow { Owner = this };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            ConnectButton.IsEnabled = false;
            NewProjectButton.IsEnabled = false;
            SetBusy(true, "正在新建项目并启动博途,首次可能需要 1 分钟左右...");
            try
            {
                if (_sessionHolder == null)
                {
                    _sessionHolder = new UiSession();
                }

                await Task.Run(() => Session.CreateProject(
                    dialog.TargetDirectory, dialog.ProjectName, dialog.TypeIdentifiers, "PLC_1",
                    dialog.ModelKey, Log));

                if (!string.IsNullOrEmpty(Session.ProjectPath))
                {
                    ProjectPathBox.Text = Session.ProjectPath;
                }

                RefreshPlcList();
                RefreshOverview();
                RefreshTagTable();
                StatusText.Text = "已新建:" + Session.ProjectName +
                                  (PlcBox.Items.Count > 0 ? " · PLC:" + PlcBox.SelectedItem : " · 未找到 PLC");
                SetHint("项目已创建并保存,接着描述功能生成 SCL 即可。");
            }
            catch (Exception ex)
            {
                string reason = ex.Message;
                if (IsDisposedError(ex))
                {
                    DropBrokenSession();
                    reason = "博途连接已经断开了(博途可能被关闭,或项目被关掉)。再点一次\"新建项目\"会自动重新连接。";
                }

                StatusText.Text = "新建失败";
                SetHint("新建项目失败:" + reason);
                Log("错误: " + reason);
                MessageBox.Show(this, reason, "新建项目失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                ConnectButton.IsEnabled = true;
                NewProjectButton.IsEnabled = true;
                SetBusy(false, null);
            }
        }

        /// <summary>组织块名对应的调度规则,给上线检查用。</summary>
        private static string ObTypeHint(string blockName)
        {
            if (string.Equals(blockName, "Main", StringComparison.OrdinalIgnoreCase))
            {
                return "块名 Main 就是 OB1,每个扫描周期执行一次";
            }

            if (string.Equals(blockName, "Startup", StringComparison.OrdinalIgnoreCase))
            {
                return "块名 Startup 对应 OB100,只在上电(启动)时执行一次";
            }

            return "启动/循环中断/硬件中断 OB 由系统按规则调用";
        }

        /// <summary>编写页选的块类型:AUTO / FB / FC / OB1 / OB100 / OB30 / DB。</summary>
        private string GetSelectedBlockKind()
        {
            if (BlockTypeBox == null)
            {
                return "AUTO";
            }

            switch (BlockTypeBox.SelectedIndex)
            {
                case 1: return "FB";
                case 2: return "FC";
                case 3: return "OB1";
                case 4: return "OB100";
                case 5: return "OB30";
                case 6: return "DB";
                default: return "AUTO";
            }
        }

        /// <summary>把块类型选择翻成给 AI 的硬性要求,选「自动」时返回空串。</summary>
        private string GetBlockTypeRequirement()
        {
            switch (GetSelectedBlockKind())
            {
                case "FB":
                    return "块类型必须是 FUNCTION_BLOCK(FB 功能块),可以有 VAR 静态区,以 END_FUNCTION_BLOCK 结尾。";
                case "FC":
                    return "块类型必须是 FUNCTION \"FC名\" : Void(FC 函数),只能用 VAR_INPUT / VAR_OUTPUT / VAR_IN_OUT / VAR_TEMP,不能有静态 VAR 区,不能声明 TON / R_TRIG,以 END_FUNCTION 结尾。";
                case "OB1":
                    return "块类型必须是 ORGANIZATION_BLOCK \"Main\"(OB1 循环组织块),逻辑写在 BEGIN 之后,以 END_ORGANIZATION_BLOCK 结尾。";
                case "OB100":
                    return "块类型必须是 ORGANIZATION_BLOCK \"Startup\"(OB100 启动组织块),只在上电时执行一次,以 END_ORGANIZATION_BLOCK 结尾。";
                case "OB30":
                    return "块类型必须是 ORGANIZATION_BLOCK \"CyclicInterrupt10ms\"(OB30 循环中断,10ms 周期),以 END_ORGANIZATION_BLOCK 结尾。";
                case "DB":
                    return "块类型必须是 DATA_BLOCK \"DB名\",按 DATA_BLOCK + { S7_Optimized_Access := 'TRUE' } + VERSION : 0.1 + STRUCT ... END_STRUCT; + BEGIN + END_DATA_BLOCK 写,只放数据,不写逻辑。";
                default:
                    return string.Empty;
            }
        }

        /// <summary>当前代码是不是 OB / DB:这两类不需要 OB1 调用,也不需要 PLC 变量表。</summary>
        private static bool IsObOrDb(string blockType)
        {
            return string.Equals(blockType, "ORGANIZATION_BLOCK", StringComparison.OrdinalIgnoreCase)
                || string.Equals(blockType, "DATA_BLOCK", StringComparison.OrdinalIgnoreCase)
                || string.Equals(blockType, "GLOBAL_DB", StringComparison.OrdinalIgnoreCase);
        }

        private async void GenerateButton_Click(object sender, RoutedEventArgs e)
        {
            await GenerateSclAsync();
        }

        private async void RegenerateButton_Click(object sender, RoutedEventArgs e)
        {
            if (SclPreviewBox.Text.Trim().Length > 0)
            {
                MessageBoxResult ok = MessageBox.Show(this,
                    "完全重做会忽略当前预览里的代码(包括你自己手改的部分),按上面的描述整段重新生成,继续吗?",
                    "确认重做", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (ok != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            await GenerateSclAsync();
        }

        /// <summary>从需求描述整段生成;「生成」「完全重做」共用这一条链路。</summary>
        private async Task GenerateSclAsync()
        {
            string prompt = PromptBox.Text.Trim();
            List<string> attachmentPaths = AttachmentPaths(_writeAttachments);
            if (prompt.Length == 0 && attachmentPaths.Count == 0)
            {
                MessageBox.Show(this, "请先描述你要实现的功能,或者添加图片/PDF;也可以点\"填入示例\"。",
                    "缺少需求", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 只发附件、不写描述时,用一句默认要求让模型先读图再生成程序
            if (prompt.Length == 0)
            {
                prompt = "请先仔细看附件里的图纸或照片,识别设备、I/O 点位和动作要求,再生成对应的控制程序。";
            }

            // 从需求描述整段生成;「生成」「完全重做」共用这一条链路。
            PlcPlatform platform = CurrentPlatform;
            string requirement = platform == PlcPlatform.Siemens ? GetBlockTypeRequirement() : string.Empty;
            if (requirement.Length > 0)
            {
                prompt += "\n\n【块类型要求】" + requirement;
            }

            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return;
            }

            List<string> images;
            try
            {
                SetHint("正在读取附件…");
                images = await Task.Run(() => AttachmentSupport.BuildDataUrls(attachmentPaths));
                prompt = AttachmentSupport.AppendAttachmentNote(prompt, images.Count);
            }
            catch (Exception ex)
            {
                SetHint("附件读取失败,本次没有生成。");
                MessageBox.Show(this, ex.Message, "附件读取失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            GenerateButton.IsEnabled = false;
            RegenerateButton.IsEnabled = false;
            _generating = true;
            SetHint("正在让 AI 生成" + (platform == PlcPlatform.Siemens ? " SCL" : " ST") + ",请稍候...(按 Esc 可停止)");
            bool generated = false;
            try
            {
                ProgramResult result = await Task.Run(() => LlmClient.GenerateProgram(prompt, null, _outputDir, config, platform, images));
                SclPreviewBox.Text = File.ReadAllText(result.CodePath);
                RememberTable(result);
                SyncTutorCode(true);
                _lastCompileOk = false;
                _tagTableCreated = false;
                SetHint(platform == PlcPlatform.Siemens
                    ? "已生成:" + Path.GetFileName(result.CodePath) + (PublicApiLocator.IsAvailable
                        ? ",确认无误后点\"写入 PLC 并编译\"。"
                        : "。离线模式:点「复制代码」贴到博途的 SCL 编辑器;也可以先去「演练」页跑一遍。")
                    : "已生成:" + ExportSummary(result) + "。把 .st 复制到 " + PlatformSoftwareName(platform) +
                      ",再按变量表建立变量。");
                generated = true;
            }
            catch (System.OperationCanceledException)
            {
                SetHint("已停止生成。");
                Log("已按 Esc 停止本次生成。");
            }
            catch (Exception ex)
            {
                SetHint("生成失败。");
                Log("错误: " + ex.Message);
                MessageBox.Show(this, ex.Message, "生成失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _generating = false;
                GenerateButton.IsEnabled = true;
                UpdateRevisionState();
            }

            if (generated)
            {
                // 产出代码的同时给出逐行讲解,这是学习模式的核心
                await ExplainCurrentCodeAsync();
            }
        }

        /// <summary>预览里只要有代码,才允许「按建议修改」和「完全重做」。</summary>
        private void UpdateRevisionState()
        {
            bool hasCode = SclPreviewBox.Text.Trim().Length > 0;
            RegenerateButton.IsEnabled = hasCode;
            ReviseButton.IsEnabled = hasCode && RevisionBox.Text.Trim().Length > 0;
        }

        /// <summary>当前选中的目标平台。</summary>
        private PlcPlatform CurrentPlatform
        {
            get
            {
                switch (PlatformBox.SelectedIndex)
                {
                    case 1: return PlcPlatform.Omron;
                    case 2: return PlcPlatform.Mitsubishi;
                    default: return PlcPlatform.Siemens;
                }
            }
        }

        private static string PlatformSoftwareName(PlcPlatform platform)
        {
            switch (platform)
            {
                case PlcPlatform.Omron: return "Sysmac Studio";
                case PlcPlatform.Mitsubishi: return "GX Works3";
                default: return "博途";
            }
        }

        /// <summary>生成结果的一句话说明:代码文件名 + 变量表文件名(有的话)。</summary>
        private static string ExportSummary(ProgramResult result)
        {
            string text = Path.GetFileName(result.CodePath);
            if (!string.IsNullOrEmpty(result.TablePath))
            {
                text += ",变量表:" + Path.GetFileName(result.TablePath);
            }

            return text;
        }

        private void RememberTable(ProgramResult result)
        {
            _programTablePath = result.TablePath;
            _programTableText = string.IsNullOrEmpty(result.TablePath) ? null : File.ReadAllText(result.TablePath);
            CopyTableButton.IsEnabled = _programTableText != null;
        }

        private void CopyTableButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_programTableText == null)
                {
                    SetHint("这次没有生成变量表,可以点「按建议修改」让 AI 补上。");
                    return;
                }

                Clipboard.SetText(_programTableText);
                SetHint("变量表已复制到剪贴板,可以直接粘到 Excel。");
            }
            catch (Exception ex)
            {
                SetHint("复制失败:" + ex.Message);
            }
        }

        private void OpenOutputButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", "\"" + _outputDir + "\"");
            }
            catch (Exception ex)
            {
                SetHint("打开文件夹失败:" + ex.Message);
            }
        }

        /// <summary>按平台调整界面:非西门子隐藏写入按钮、收缩右侧博途专用面板、改按钮文案。</summary>
        private void ApplyPlatformUi()
        {
            PlcPlatform platform = CurrentPlatform;
            bool siemens = platform == PlcPlatform.Siemens;
            _appliedPlatformIndex = PlatformBox.SelectedIndex;

            GenerateStepTitleText.Text = siemens ? "③ 生成并写入 PLC" : "③ 生成代码并导出";
            GenerateButton.Content = siemens ? "生成 SCL 代码" : "生成 ST 代码";
            PreviewTitleText.Text = siemens ? "SCL 预览" : "ST 预览";
            PlatformHint.Text = siemens
                ? "一键写入并编译"
                : "生成 ST + 变量表,复制到 " + PlatformSoftwareName(platform);

            BlockTypeBox.IsEnabled = siemens;
            BlockTypeBox.Opacity = siemens ? 1.0 : 0.5;
            BlockTypeHint.Text = siemens
                ? "FB 能自锁/定时;FC 只算结果;OB 是调度入口;DB 只存数据"
                : "该平台没有 TIA 的 FB/FC/OB/DB 分类,直接生成一个 ST 程序";

            ExecuteButton.Visibility = siemens ? Visibility.Visible : Visibility.Collapsed;
            SaveCheckBox.Visibility = siemens ? Visibility.Visible : Visibility.Collapsed;
            WriteSideColumn.Width = new GridLength(siemens ? 356 : 0);
            CopyTableButton.Visibility = siemens ? Visibility.Collapsed : Visibility.Visible;
            CopyTableButton.IsEnabled = !siemens && _programTableText != null;
            OpenOutputButton.Visibility = siemens ? Visibility.Collapsed : Visibility.Visible;
            CopyCodeButton.ToolTip = siemens
                ? "复制到剪贴板,可以粘贴到博途的 SCL 编辑器里(没有 Openness 时用这条路径)"
                : "复制到剪贴板,可以粘贴到 " + PlatformSoftwareName(platform) + " 的 ST 编辑器里";

            if (!siemens)
            {
                TagTableButton.IsEnabled = false;
                Ob1Button.IsEnabled = false;
                CheckButton.IsEnabled = false;
            }
            else
            {
                CheckButton.IsEnabled = true;
            }
        }

        /// <summary>切换平台:已生成过代码时先确认,因为 SCL 和 ST 不能混着改。</summary>
        private void PlatformBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_switchingPlatform || !IsLoaded)
            {
                return;
            }

            if (SclPreviewBox != null && SclPreviewBox.Text.Trim().Length > 0)
            {
                MessageBoxResult ok = MessageBox.Show(this,
                    "切换目标平台会清空当前预览和变量表,需要按新平台重新生成,继续吗?",
                    "切换平台", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (ok != MessageBoxResult.Yes)
                {
                    _switchingPlatform = true;
                    PlatformBox.SelectedIndex = _appliedPlatformIndex;
                    _switchingPlatform = false;
                    return;
                }

                SclPreviewBox.Text = string.Empty;
                _programTablePath = null;
                _programTableText = null;
                _lastCompileOk = false;
                _tagTableCreated = false;
                UpdateRevisionState();
            }

            ApplyPlatformUi();
        }

        private void SclPreviewBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateRevisionState();
        }

        private void RevisionBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateRevisionState();
        }

        /// <summary>按建议在原代码上做增量修改,不整段重写。</summary>
        private async void ReviseButton_Click(object sender, RoutedEventArgs e)
        {
            string previous = SclPreviewBox.Text.Trim();
            string suggestion = RevisionBox.Text.Trim();
            // 文本必须在 UI 线程读好,后台线程碰控件会抛"调用线程无法访问此对象"
            string originalRequest = PromptBox.Text.Trim();
            if (previous.Length == 0)
            {
                MessageBox.Show(this, "还没有代码可以改,先用「生成 SCL 代码」生成一段。",
                    "缺少代码", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (suggestion.Length == 0)
            {
                MessageBox.Show(this, "请在\"修改建议\"里写清楚要改什么,例如:加一个急停常闭触点、延时改成 5 秒。",
                    "缺少修改建议", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return;
            }

            PlcPlatform platform = CurrentPlatform;

            // 先和 AI 把"到底改哪里"聊清楚,确认后再执行修改
            string reviseContext = BuildSclReviseContext(previous, originalRequest);
            ReviseDialog dialog = new ReviseDialog(
                platform == PlcPlatform.Siemens ? "编写页 SCL 程序" : "编写页 ST 程序",
                reviseContext, suggestion, config) { Owner = this };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            suggestion = dialog.FinalInstruction;

            string previousTable = _programTableText;
            ReviseButton.IsEnabled = false;
            RegenerateButton.IsEnabled = false;
            SetHint("正在按建议修改,请稍候...");
            try
            {
                ProgramResult result = await Task.Run(() => LlmClient.ReviseProgram(
                    previous, previousTable, originalRequest, suggestion, _outputDir, config, platform));
                SclPreviewBox.Text = File.ReadAllText(result.CodePath);
                RememberTable(result);
                SyncTutorCode(true);
                _lastCompileOk = false;
                _tagTableCreated = false;
                SetHint(platform == PlcPlatform.Siemens
                    ? "已按建议修改:" + Path.GetFileName(result.CodePath) + ",核对后再写入 PLC。"
                    : "已按建议修改:" + ExportSummary(result) + "。重新复制到 " +
                      PlatformSoftwareName(platform) + ",并按变量表核对地址。");
                Log("已按建议修改" + (platform == PlcPlatform.Siemens ? " SCL:" : " ST:") +
                    Path.GetFileName(result.CodePath));
            }
            catch (Exception ex)
            {
                SetHint("修改失败,当前代码保持不变。");
                Log("错误: " + ex);
                MessageBox.Show(this, ex.Message, "修改失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                UpdateRevisionState();
            }
        }

        // ===== 梯形图页 =====

        /// <summary>最近一次生成的梯形图;null 表示还没生成。</summary>
        private LadderProgram _ladder;

        /// <summary>上一版梯形图的原始 JSON,「按建议修改」时作为基线交给模型。</summary>
        private string _ladderJson;

        /// <summary>演练用的软 PLC:布尔、数值、定时器和计数器状态都在里面。</summary>
        private LadderSimulator _ladderSim;

        /// <summary>演练面板上的状态灯,key 是变量名。</summary>
        private readonly List<KeyValuePair<string, Ellipse>> _ladderLamps = new List<KeyValuePair<string, Ellipse>>();

        /// <summary>数值变量(计数器设定值、比较操作数)的显示和输入框。</summary>
        private readonly List<LadderNumberBinding> _ladderNumbers = new List<LadderNumberBinding>();

        /// <summary>当前这张梯形图的变量是否已经写进 PLC 变量表(给上线检查用)。</summary>
        private bool _ladderTagsWritten;

        private DispatcherTimer _ladderTimer;
        private bool _ladderRunning;
        private int _ladderScanCount;

        /// <summary>梯形图「全屏查看」:只在软件窗口内收起其它界面,不切到电脑全屏。</summary>
        private bool _ladderFullscreen;

        /// <summary>梯形图「手动编辑」:画布切成可编辑视图,左侧显示模块库。</summary>
        private bool _ladderEditing;

        /// <summary>描述区是否已收起(收起后只留一行提示,把高度让给梯形图)。</summary>
        private bool _ladderRequestFolded;

        /// <summary>演练区是否已收起输入按钮和输出状态。</summary>
        private bool _ladderSimFolded;

        /// <summary>右侧变量表是否被「变量表」按钮临时隐藏。</summary>
        private bool _ladderTagHidden;

        /// <summary>变量表隐藏前的宽度,恢复时用。</summary>
        private double _ladderTagWidth = 300;

        /// <summary>进全屏前变量表是否本来就是隐藏的。</summary>
        private bool _ladderTagHiddenBeforeFullscreen;

        /// <summary>模块库按钮按下后是否已经开始拖拽。</summary>
        private bool _paletteDragging;
        private Point _paletteDragOrigin;

        /// <summary>进入全屏前说明面板是否展开,退出时还原。</summary>
        private bool _ladderExplainRestore;

        private void LadderFullscreenButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladderFullscreen)
            {
                ExitLadderFullscreen();
                return;
            }

            EnterLadderFullscreen();
        }

        /// <summary>收起/展开描述区,把纵向空间让给梯形图。</summary>
        private void LadderFoldButton_Click(object sender, RoutedEventArgs e)
        {
            ApplyLadderRequestFolded(!_ladderRequestFolded);
        }

        private void ApplyLadderRequestFolded(bool folded)
        {
            _ladderRequestFolded = folded;

            LadderRequestBody.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
            LadderFoldedInfo.Visibility = folded ? Visibility.Visible : Visibility.Collapsed;
            LadderHeadBlock.Visibility = folded && !_ladderFullscreen ? Visibility.Collapsed : Visibility.Visible;

            LadderFoldButton.Content = folded ? "展开" : "收起";
            LadderFoldButton.ToolTip = folded
                ? "展开描述区,可以改要求和修改建议"
                : "收起描述区,给梯形图留更多显示空间";
        }

        /// <summary>收起/展开演练的输入按钮和输出状态。</summary>
        private void LadderSimFoldButton_Click(object sender, RoutedEventArgs e)
        {
            _ladderSimFolded = !_ladderSimFolded;
            LadderSimBody.Visibility = _ladderSimFolded ? Visibility.Collapsed : Visibility.Visible;
            LadderSimFoldButton.Content = _ladderSimFolded ? "展开" : "收起";
            LadderSimFoldButton.ToolTip = _ladderSimFolded
                ? "展开输入按钮和输出状态"
                : "收起输入按钮和输出状态,只留工具条";
        }

        /// <summary>显示/隐藏右侧变量表,把横向宽度让给梯形图。</summary>
        private void LadderTagToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladderFullscreen)
            {
                return;
            }

            ApplyLadderTagVisible(_ladderTagHidden);
        }

        private void ApplyLadderTagVisible(bool visible)
        {
            if (visible)
            {
                LadderTagCard.Visibility = Visibility.Visible;
                LadderTagColumn.Width = new GridLength(_ladderTagWidth);
                LadderGapColumn.Width = new GridLength(8);
                LadderTagToggleButton.Content = "变量表";
                LadderTagToggleButton.ToolTip = "隐藏右侧变量表,把宽度让给梯形图";
            }
            else
            {
                if (LadderTagColumn.ActualWidth > 80)
                {
                    _ladderTagWidth = LadderTagColumn.ActualWidth;
                }

                LadderTagCard.Visibility = Visibility.Collapsed;
                LadderTagColumn.Width = new GridLength(0);
                LadderGapColumn.Width = new GridLength(0);
                LadderTagToggleButton.Content = "显示变量表";
                LadderTagToggleButton.ToolTip = "重新显示右侧变量表";
            }

            _ladderTagHidden = !visible;
        }

        /// <summary>软件内全屏:收起顶部导航、描述区、变量表和说明,只留梯形图和演练输入。</summary>
        private void EnterLadderFullscreen()
        {
            if (_ladderFullscreen)
            {
                return;
            }

            _ladderFullscreen = true;
            _ladderExplainRestore = LadderExplainPanel.IsExpanded;
            _ladderTagHiddenBeforeFullscreen = _ladderTagHidden;

            TopNav.Visibility = Visibility.Collapsed;
            PageHost.Margin = new Thickness(10, 8, 10, 10);

            LadderHeadBlock.Visibility = Visibility.Collapsed;
            LadderRequestCard.Visibility = Visibility.Collapsed;
            LadderActionButtons.Visibility = Visibility.Collapsed;

            LadderTagCard.Visibility = Visibility.Collapsed;
            LadderTagColumn.Width = new GridLength(0);
            LadderGapColumn.Width = new GridLength(0);
            LadderTagToggleButton.Visibility = Visibility.Collapsed;

            LadderExplainPanel.IsExpanded = false;

            LadderFullscreenButton.Content = "退出全屏";
            LadderFullscreenButton.ToolTip = "回到普通视图(也可以按 Esc)";
        }

        private void ExitLadderFullscreen()
        {
            if (!_ladderFullscreen)
            {
                return;
            }

            _ladderFullscreen = false;

            TopNav.Visibility = Visibility.Visible;
            PageHost.Margin = new Thickness(20, 16, 20, 18);

            LadderHeadBlock.Visibility = Visibility.Visible;
            LadderRequestCard.Visibility = Visibility.Visible;
            LadderActionButtons.Visibility = Visibility.Visible;

            LadderTagToggleButton.Visibility = Visibility.Visible;
            ApplyLadderTagVisible(!_ladderTagHiddenBeforeFullscreen);
            ApplyLadderRequestFolded(_ladderRequestFolded);

            if (_ladderExplainRestore && LadderExplainPanel.Visibility == Visibility.Visible)
            {
                LadderExplainPanel.IsExpanded = true;
            }

            LadderFullscreenButton.Content = "全屏查看";
            LadderFullscreenButton.ToolTip = "只留梯形图和演练输入,右侧变量表、顶部导航和描述区暂时收起;再点一次或按 Esc 退出";
        }

        private async void LadderGenerateButton_Click(object sender, RoutedEventArgs e)
        {
            await GenerateLadderAsync();
        }

        private async void LadderRegenerateButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladder != null)
            {
                MessageBoxResult ok = MessageBox.Show(this,
                    "完全重做会丢掉当前这张梯形图,按上面的控制要求整张重新画,继续吗?",
                    "确认重做", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (ok != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            await GenerateLadderAsync();
        }

        /// <summary>从控制要求整张生成;「生成梯形图」「完全重做」共用这一条链路。</summary>
        private async Task GenerateLadderAsync()
        {
            string request = LadderRequestBox.Text.Trim();
            List<string> attachmentPaths = AttachmentPaths(_ladderAttachments);
            if (request.Length == 0 && attachmentPaths.Count == 0)
            {
                MessageBox.Show(this,
                    "请先写下控制要求,也可以只添加图片/PDF(比如接线图、设备照片、图纸)。",
                    "缺少要求", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 只发附件、不写描述时,用一句默认要求让模型先读图再画梯形图
            if (request.Length == 0)
            {
                request = "请先仔细看附件里的图纸或照片,识别输入输出点位和动作顺序,画出对应的梯形图。";
            }

            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return;
            }

            // 开始生成时先把描述区展开,状态和进度才看得见
            if (_ladderRequestFolded)
            {
                ApplyLadderRequestFolded(false);
            }

            List<string> images;
            try
            {
                LadderStatusText.Text = "正在读取附件…";
                images = await Task.Run(() => AttachmentSupport.BuildDataUrls(attachmentPaths));
                request = AttachmentSupport.AppendAttachmentNote(request, images.Count);
            }
            catch (Exception ex)
            {
                LadderStatusText.Text = "附件读取失败,本次没有生成。";
                MessageBox.Show(this, ex.Message, "附件读取失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            LadderGenerateButton.IsEnabled = false;
            LadderRegenerateButton.IsEnabled = false;
            _generating = true;
            LadderStatusText.Text = "正在让 AI 画梯形图,请稍候...(按 Esc 可停止)";
            try
            {
                string json = await Task.Run(() => LlmClient.GenerateLadder(request, config, images));
                ApplyLadderJson(json, "已生成");
            }
            catch (System.OperationCanceledException)
            {
                LadderStatusText.Text = "已停止生成。";
                Log("已按 Esc 停止本次梯形图生成。");
            }
            catch (Exception ex)
            {
                LadderStatusText.Text = "生成失败。";
                Log("错误: " + ex.Message);
                MessageBox.Show(this, ex.Message, "生成梯形图失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _generating = false;
                LadderGenerateButton.IsEnabled = true;
                UpdateLadderRevisionState();
            }
        }

        /// <summary>按建议只改相关梯级,其余沿用上一版。</summary>
        private async void LadderReviseButton_Click(object sender, RoutedEventArgs e)
        {
            string suggestion = LadderRevisionBox.Text.Trim();
            // 同样在 UI 线程先取出控制要求文本,供后台调用使用
            string originalRequest = LadderRequestBox.Text.Trim();
            if (_ladder == null || string.IsNullOrWhiteSpace(_ladderJson))
            {
                MessageBox.Show(this, "还没有梯形图可以改,先点「生成梯形图」。",
                    "缺少梯形图", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (suggestion.Length == 0)
            {
                MessageBox.Show(this, "请在\"修改建议\"里写清楚要改什么,例如:停止按钮改成常开、延时改成 5 秒。",
                    "缺少修改建议", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return;
            }

            // 先和 AI 把"到底改哪里"聊清楚,确认后再重画梯形图
            ReviseDialog dialog = new ReviseDialog("梯形图页 梯形图", BuildLadderReviseContext(originalRequest),
                suggestion, config) { Owner = this };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            suggestion = dialog.FinalInstruction;

            LadderReviseButton.IsEnabled = false;
            LadderRegenerateButton.IsEnabled = false;
            LadderStatusText.Text = "正在按建议修改梯形图,请稍候...";
            try
            {
                string json = await Task.Run(() => LlmClient.ReviseLadder(
                    _ladderJson, originalRequest, suggestion, config));
                ApplyLadderJson(json, "已按建议修改");
                Log("梯形图已按建议修改:" + _ladder.Title);
            }
            catch (Exception ex)
            {
                LadderStatusText.Text = "修改失败,当前梯形图保持不变。";
                Log("错误: " + ex.Message);
                MessageBox.Show(this, ex.Message, "修改梯形图失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                UpdateLadderRevisionState();
            }
        }

        /// <summary>把 AI 返回的 JSON 解析成梯形图并刷新界面,生成和修改共用。</summary>
        private void ApplyLadderJson(string json, string actionText)
        {
            LadderProgram program = LadderProgram.Parse(json);

            _ladder = program;
            _ladderJson = json;
            _ladderSim = new LadderSimulator(program);
            _ladderTagsWritten = false;
            _tagTableCreated = false;

            LadderTitleText.Text = program.Title;
            LadderDescText.Text = program.Description;
            LadderExplainText.Text = program.Explanation;
            LadderExplainPanel.Visibility = string.IsNullOrWhiteSpace(program.Explanation)
                ? Visibility.Collapsed
                : Visibility.Visible;
            LadderExplainPanel.IsExpanded = true;
            LadderTagList.ItemsSource = program.Tags;

            if (_ladderEditing)
            {
                LadderEditorCanvas.SetProgram(program, true);
                LadderEditorCanvas.SetSimulator(_ladderSim);
            }

            StopLadderScan();
            _ladderScanCount = 0;

            RefreshLadderInputs();
            RefreshLadderUi();
            var unsupported = LadderProgram.UnsupportedActions(program);
            LadderStatusText.Text = actionText + " " + program.Rungs.Count + " 个梯级,按住下面的输入按钮试试。" +
                (unsupported.Count == 0
                    ? string.Empty
                    : " 注意:本图含演练不支持的指令(" + string.Join("、", unsupported) + "),这些梯级只显示、不参与仿真。");
            Log(actionText + "梯形图:" + program.Title + "," + program.Rungs.Count + " 个梯级");
        }

        /// <summary>有梯形图才能「按建议修改」,填了建议才能点。</summary>
        private void UpdateLadderRevisionState()
        {
            bool hasLadder = _ladder != null;
            LadderRegenerateButton.IsEnabled = hasLadder;
            LadderReviseButton.IsEnabled = hasLadder && LadderRevisionBox.Text.Trim().Length > 0;
        }

        private void LadderRevisionBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateLadderRevisionState();
        }

        // ===== 梯形图手动编辑(模块库 + 可编辑画布) =====

        /// <summary>把模块库按分类铺到左侧面板;每个模块既能点一下插入,也能拖到画布的 + 上。</summary>
        private void BuildLadderPalette()
        {
            LadderPaletteHost.Children.Clear();
            foreach (KeyValuePair<string, List<LadderModule>> group in LadderModuleCatalog.Grouped())
            {
                TextBlock title = new TextBlock
                {
                    Text = group.Key,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("MutedBrush"),
                    Margin = new Thickness(2, 8, 0, 4)
                };
                LadderPaletteHost.Children.Add(title);

                foreach (LadderModule module in group.Value)
                {
                    Button button = new Button
                    {
                        Content = module.Name,
                        Height = 26,
                        Margin = new Thickness(0, 0, 0, 4),
                        FontSize = 11.5,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(8, 0, 4, 0),
                        Tag = module,
                        ToolTip = module.Hint
                    };
                    button.Click += (sender, e) => LadderPaletteModuleClick((LadderModule)((Button)sender).Tag);
                    button.PreviewMouseLeftButtonDown += PaletteButton_PreviewMouseLeftButtonDown;
                    button.PreviewMouseMove += PaletteButton_PreviewMouseMove;
                    LadderPaletteHost.Children.Add(button);
                }
            }
        }

        private void PaletteButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _paletteDragging = false;
            _paletteDragOrigin = e.GetPosition(this);
        }

        private void PaletteButton_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _paletteDragging)
            {
                return;
            }

            Point now = e.GetPosition(this);
            if (Math.Abs(now.X - _paletteDragOrigin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(now.Y - _paletteDragOrigin.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            Button button = sender as Button;
            LadderModule module = button == null ? null : button.Tag as LadderModule;
            if (module == null)
            {
                return;
            }

            _paletteDragging = true;
            using (LadderDragGhost ghost = LadderDragGhost.Start(button, module))
            {
                DragDrop.DoDragDrop(button, new DataObject(LadderEditorView.ModuleFormat, module.Key),
                    DragDropEffects.Copy);
            }

            _paletteDragging = false;
        }

        /// <summary>点模块库(不拖):插到当前选中位置或末尾。</summary>
        private void LadderPaletteModuleClick(LadderModule module)
        {
            if (module == null)
            {
                return;
            }

            if (!_ladderEditing)
            {
                EnterLadderEditing();
            }

            LadderEditorCanvas.AppendModule(module);
        }

        private void LadderEditModeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladderEditing)
            {
                ExitLadderEditing();
            }
            else
            {
                EnterLadderEditing();
            }
        }

        private void EnterLadderEditing()
        {
            if (_ladder == null)
            {
                _ladder = LadderEditing.CreateBlank("手动梯形图");
                _ladder.Rungs.Add(LadderEditing.CreateRung("coil"));
                _ladderSim = new LadderSimulator(_ladder);
            }

            _ladderEditing = true;
            LadderEditModeButton.Content = "退出编辑";
            LadderEditBar.Visibility = Visibility.Visible;
            LadderPalettePanel.Visibility = Visibility.Visible;
            LadderCanvas.Visibility = Visibility.Collapsed;
            LadderEditorCanvas.Visibility = Visibility.Visible;
            LadderEditorCanvas.SetProgram(_ladder, true);
            LadderEditorCanvas.SetSimulator(_ladderSim);
            LadderTagList.ItemsSource = _ladder.Tags;
            LadderTitleText.Text = _ladder.Title;
            LadderDescText.Text = _ladder.Description;
            UpdateLadderRevisionState();

            StopLadderScan();
            RefreshLadderInputs();
            RefreshLadderUi();
            LadderStatusText.Text = "手动编辑:从左侧拖模块到 + 上,双击模块改参数,右键可删除/并联/左右移动。";
        }

        private void ExitLadderEditing()
        {
            _ladderEditing = false;
            LadderEditModeButton.Content = "手动编辑";
            LadderEditBar.Visibility = Visibility.Collapsed;
            LadderPalettePanel.Visibility = Visibility.Collapsed;
            LadderEditorCanvas.Visibility = Visibility.Collapsed;
            LadderCanvas.Visibility = Visibility.Visible;

            if (_ladder != null)
            {
                _ladderJson = _ladder.ToJson();
                LadderTagList.ItemsSource = _ladder.Tags;
                LadderCanvas.RefreshProgram();
                LadderStatusText.Text = "已退出编辑:" + _ladder.Rungs.Count + " 个梯级,可演练、转 SCL 或写入 PLC。";
            }

            UpdateLadderRevisionState();
            RefreshLadderInputs();
            RefreshLadderUi();
        }

        /// <summary>画布里改了任何东西:重建仿真、同步 JSON、刷新演练和变量表。</summary>
        private void LadderEditor_ProgramChanged(object sender, EventArgs e)
        {
            if (_ladder == null)
            {
                return;
            }

            _ladderJson = _ladder.ToJson();
            _ladderSim = new LadderSimulator(_ladder);
            _ladderTagsWritten = false;
            _tagTableCreated = false;

            LadderEditorCanvas.SetSimulator(_ladderSim);
            LadderTagList.ItemsSource = _ladder.Tags;
            LadderTitleText.Text = _ladder.Title;
            LadderDescText.Text = _ladder.Description;
            LadderCanvas.RefreshProgram();
            LadderStatusText.Text = "手动编辑:" + _ladder.Rungs.Count + " 个梯级。" +
                                    (string.IsNullOrWhiteSpace(LadderEditorCanvas.SelectionText)
                                        ? string.Empty
                                        : " 当前选中 " + LadderEditorCanvas.SelectionText + "。");

            StopLadderScan();
            RefreshLadderInputs();
            RefreshLadderUi();
            UpdateLadderRevisionState();
        }

        private void LadderAddRungButton_Click(object sender, RoutedEventArgs e)
        {
            LadderEditorCanvas.AddRung();
        }

        private void LadderEditPropsButton_Click(object sender, RoutedEventArgs e)
        {
            if (!LadderEditorCanvas.HasSelection)
            {
                MessageBox.Show(this, "先在画布里点中一个触点/比较/输出框,再点「编辑选中模块」。",
                    "没有选中模块", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            LadderEditorCanvas.EditSelected();
        }

        private void LadderEditTagButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladder == null)
            {
                _ladder = LadderEditing.CreateBlank("手动梯形图");
                _ladder.Rungs.Add(LadderEditing.CreateRung("coil"));
                _ladderSim = new LadderSimulator(_ladder);
            }

            if (!LadderTagWindow.Edit(this, _ladder))
            {
                return;
            }

            if (_ladderEditing)
            {
                LadderEditorCanvas.SetProgram(_ladder, true);
            }

            LadderTagList.ItemsSource = null;
            LadderTagList.ItemsSource = _ladder.Tags;
            _ladderTagsWritten = false;
            _tagTableCreated = false;
            RefreshLadderInputs();
            RefreshLadderUi();
            LadderStatusText.Text = "变量表已更新:" + _ladder.Tags.Count + " 个变量。";
        }

        private void LadderEditClearButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladder == null)
            {
                return;
            }

            MessageBoxResult ok = MessageBox.Show(this,
                "清空这张梯形图的所有梯级?变量表保留。", "清空梯形图",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ok != MessageBoxResult.Yes)
            {
                return;
            }

            _ladder.Rungs.Clear();
            _ladder.Rungs.Add(LadderEditing.CreateRung("coil"));
            LadderEditorCanvas.SetProgram(_ladder, true);
            LadderEditor_ProgramChanged(this, EventArgs.Empty);
        }

        /// <summary>保存成 .lvlad(内容就是梯形图的 JSON,和 AI 用的是同一套结构)。</summary>
        private void LadderEditSaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladder == null)
            {
                MessageBox.Show(this, "还没有梯形图可以保存。", "没有梯形图",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            Microsoft.Win32.SaveFileDialog dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存梯形图工程",
                Filter = "梯形图工程 (*.lvlad)|*.lvlad|JSON 文件 (*.json)|*.json",
                DefaultExt = ".lvlad",
                FileName = SafeFileName(_ladder.Title)
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            try
            {
                _ladderJson = _ladder.ToJson();
                File.WriteAllText(dialog.FileName, _ladderJson, new UTF8Encoding(false));
                LadderStatusText.Text = "工程已保存:" + Path.GetFileName(dialog.FileName);
                Log("已保存梯形图工程:" + dialog.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存失败 —— " + ex.Message, "保存失败",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>打开之前保存的梯形图工程(允许空梯级/空条件链)。</summary>
        private void LadderEditOpenButton_Click(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFileDialog dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "打开梯形图工程",
                Filter = "梯形图工程 (*.lvlad;*.json)|*.lvlad;*.json|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            try
            {
                string json = File.ReadAllText(dialog.FileName);
                LadderProgram program = LadderProgram.Parse(json, true);
                _ladder = program;
                _ladderJson = program.ToJson();
                _ladderSim = new LadderSimulator(program);
                _ladderTagsWritten = false;
                _tagTableCreated = false;

                LadderTitleText.Text = program.Title;
                LadderDescText.Text = program.Description;
                LadderExplainText.Text = program.Explanation;
                LadderExplainPanel.Visibility = string.IsNullOrWhiteSpace(program.Explanation)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                LadderTagList.ItemsSource = program.Tags;

                if (!_ladderEditing)
                {
                    EnterLadderEditing();
                }
                else
                {
                    LadderEditorCanvas.SetProgram(program, true);
                    LadderEditorCanvas.SetSimulator(_ladderSim);
                }

                LadderEditor_ProgramChanged(this, EventArgs.Empty);
                LadderStatusText.Text = "已打开工程:" + Path.GetFileName(dialog.FileName) +
                                        "," + program.Rungs.Count + " 个梯级。";
                Log("已打开梯形图工程:" + dialog.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开失败 —— " + ex.Message, "打开失败",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>把标题清成合法文件名,省得用户自己改。</summary>
        private static string SafeFileName(string title)
        {
            string name = string.IsNullOrWhiteSpace(title) ? "梯形图" : title.Trim();
            foreach (char bad in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(bad, '_');
            }

            return name;
        }

        /// <summary>按变量表重建演练面板:布尔量给状态灯/点动按钮,数值量给可编辑输入框。</summary>
        private void RefreshLadderInputs()
        {
            LadderInputPanel.Children.Clear();
            _ladderLamps.Clear();
            _ladderNumbers.Clear();
            if (_ladder == null || _ladderSim == null)
            {
                return;
            }

            List<string> names = CollectTagNames();
            if (names.Count == 0)
            {
                TextBlock none = new TextBlock
                {
                    Text = "这张图里没有可操作的变量。",
                    FontSize = 12,
                    Foreground = (Brush)FindResource("MutedBrush")
                };
                LadderInputPanel.Children.Add(none);
                return;
            }

            foreach (string name in names)
            {
                LadderTag tag = FindTag(name);
                string kind = tag == null ? _ladderSim.KindOf(name) : (tag.IsBool ? "Bool" : (tag.IsTime ? "Time" : "Int"));
                bool isBool = kind == "Bool";
                bool isInput = isBool && tag != null && tag.IsInput;
                string address = tag == null ? string.Empty : (tag.Address ?? string.Empty);
                string comment = tag == null ? string.Empty : (tag.Comment ?? string.Empty);

                Border card = new Border
                {
                    Background = BrushFrom(0xFA, 0xFB, 0xFD),
                    BorderBrush = (Brush)FindResource("LineBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 10, 8),
                    MinWidth = isInput || !isBool ? 148 : 112
                };

                StackPanel content = new StackPanel();

                DockPanel head = new DockPanel();
                Ellipse lamp = null;
                if (isBool)
                {
                    lamp = new Ellipse
                    {
                        Width = 11,
                        Height = 11,
                        Stroke = BrushFrom(0xB9, 0xC0, 0xCA),
                        StrokeThickness = 1,
                        Fill = BrushFrom(0xD6, 0xDB, 0xE2),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 7, 0)
                    };
                    DockPanel.SetDock(lamp, Dock.Left);
                    head.Children.Add(lamp);
                }

                TextBlock title = new TextBlock
                {
                    Text = name,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = BrushFrom(0x1F, 0x23, 0x28),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                head.Children.Add(title);
                content.Children.Add(head);

                string detail = address + (comment.Length == 0 ? string.Empty : " · " + comment);
                if (detail.Length > 0)
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = detail,
                        FontSize = 9.5,
                        Foreground = (Brush)FindResource("MutedBrush"),
                        Margin = new Thickness(18, 1, 0, 0),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }

                if (!isBool)
                {
                    TextBlock current = new TextBlock
                    {
                        Text = CurrentValueText(name, kind),
                        FontSize = 10,
                        Foreground = (Brush)FindResource("MutedBrush"),
                        Margin = new Thickness(18, 3, 0, 0)
                    };
                    content.Children.Add(current);

                    TextBox input = new TextBox
                    {
                        Text = InputValueText(name, kind),
                        Width = 88,
                        Height = 26,
                        FontSize = 11,
                        Padding = new Thickness(6, 3, 6, 3),
                        Margin = new Thickness(18, 4, 0, 0),
                        Tag = name,
                        ToolTip = kind == "Time" ? "按秒填写,例如 3 表示 3 秒" : "设定值/比较值,扫描后生效"
                    };
                    input.KeyDown += LadderNumber_KeyDown;
                    input.LostFocus += LadderNumber_LostFocus;
                    content.Children.Add(input);
                    _ladderNumbers.Add(new LadderNumberBinding { Name = name, Kind = kind, Input = input, Display = current });
                }
                else if (isInput)
                {
                    Button hold = new Button
                    {
                        Content = "按住",
                        Height = 22,
                        FontSize = 11,
                        Margin = new Thickness(18, 6, 0, 0),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(12, 0, 12, 0),
                        Tag = name,
                        ToolTip = "按住为 TRUE,松开为 FALSE(点动)"
                    };
                    hold.PreviewMouseLeftButtonDown += LadderInput_Pressed;
                    hold.PreviewMouseLeftButtonUp += LadderInput_Released;
                    hold.MouseLeave += LadderInput_Leave;
                    content.Children.Add(hold);
                }

                card.Child = content;
                LadderInputPanel.Children.Add(card);
                if (lamp != null)
                {
                    _ladderLamps.Add(new KeyValuePair<string, Ellipse>(name, lamp));
                }
            }
        }

        private sealed class LadderNumberBinding
        {
            public string Name;
            public string Kind;
            public TextBox Input;
            public TextBlock Display;
        }

        private string CurrentValueText(string name, string kind)
        {
            if (_ladderSim == null)
            {
                return string.Empty;
            }

            if (kind == "Time")
            {
                return "当前 " + LadderSimulator.FormatDuration(_ladderSim.GetNumber(name));
            }

            return "当前 " + LadderSimulator.FormatCount(_ladderSim.GetNumber(name));
        }

        private string InputValueText(string name, string kind)
        {
            if (_ladderSim == null)
            {
                return "0";
            }

            double value = _ladderSim.GetNumber(name);
            if (kind == "Time")
            {
                return (value / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
            }

            return LadderSimulator.FormatCount(value);
        }

        private void LadderNumber_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ApplyLadderNumber(sender as TextBox);
                e.Handled = true;
            }
        }

        private void LadderNumber_LostFocus(object sender, RoutedEventArgs e)
        {
            ApplyLadderNumber(sender as TextBox);
        }

        private void ApplyLadderNumber(TextBox input)
        {
            if (input == null || _ladderSim == null)
            {
                return;
            }

            string name = input.Tag as string;
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            double value;
            if (!double.TryParse(input.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                input.Text = InputValueText(name, _ladderSim.KindOf(name));
                return;
            }

            string kind = _ladderSim.KindOf(name);
            _ladderSim.SetNumber(name, kind == "Time" ? value * 1000 : value);
            ScanLadder();
        }

        /// <summary>变量表里的变量 + 梯级里实际用到的变量(有些 AI 会漏写 tags)。</summary>
        private List<string> CollectTagNames()
        {
            List<string> names = new List<string>();
            HashSet<string> seen = new HashSet<string>();
            if (_ladder == null)
            {
                return names;
            }

            foreach (LadderTag tag in _ladder.Tags)
            {
                if (!string.IsNullOrEmpty(tag.Name) && seen.Add(tag.Name))
                {
                    names.Add(tag.Name);
                }
            }

            foreach (LadderRung rung in _ladder.Rungs)
            {
                if (!string.IsNullOrEmpty(rung.Out) && seen.Add(rung.Out))
                {
                    names.Add(rung.Out);
                }

                CollectLogicTags(rung.Logic, names, seen);
                CollectLogicTags(rung.ResetLogic, names, seen);
                CollectOperandTag(rung.Preset, names, seen);
                CollectOperandTag(rung.CvOut, names, seen);
            }

            return names;
        }

        private static void CollectLogicTags(LadderLogic logic, List<string> names, HashSet<string> seen)
        {
            if (logic == null)
            {
                return;
            }

            string type = (logic.Type ?? "contact").ToLowerInvariant();
            if (type == "series" || type == "parallel")
            {
                foreach (LadderLogic item in logic.Items)
                {
                    CollectLogicTags(item, names, seen);
                }

                return;
            }

            if (type == "compare")
            {
                CollectOperandTag(logic.Left, names, seen);
                CollectOperandTag(logic.Right, names, seen);
                return;
            }

            if (!string.IsNullOrEmpty(logic.Tag) && seen.Add(logic.Tag))
            {
                names.Add(logic.Tag);
            }
        }

        private static void CollectOperandTag(string operand, List<string> names, HashSet<string> seen)
        {
            string text = (operand ?? string.Empty).Trim();
            if (text.Length == 0 || LadderSimulator.IsLiteral(text))
            {
                return;
            }

            if (seen.Add(text))
            {
                names.Add(text);
            }
        }

        private LadderTag FindTag(string name)
        {
            if (_ladder == null)
            {
                return null;
            }

            foreach (LadderTag tag in _ladder.Tags)
            {
                if (string.Equals(tag.Name, name, StringComparison.Ordinal))
                {
                    return tag;
                }
            }

            return null;
        }

        private void LadderInput_Pressed(object sender, MouseButtonEventArgs e)
        {
            Button button = sender as Button;
            if (button == null || _ladder == null)
            {
                return;
            }

            string name = button.Tag as string;
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            _ladderSim.SetBool(name, true);
            ScanLadder();
            e.Handled = true;
        }

        private void LadderInput_Released(object sender, MouseButtonEventArgs e)
        {
            ReleaseLadderInput(sender);
            e.Handled = true;
        }

        private void LadderInput_Leave(object sender, MouseEventArgs e)
        {
            ReleaseLadderInput(sender);
        }

        private void ReleaseLadderInput(object sender)
        {
            Button button = sender as Button;
            if (button == null || _ladder == null)
            {
                return;
            }

            string name = button.Tag as string;
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            _ladderSim.SetBool(name, false);
            ScanLadder();
        }

        /// <summary>手动扫描一个周期(和 PLC 的一个扫描周期一样,定时器走 100ms)。</summary>
        private void ScanLadder()
        {
            if (_ladder == null || _ladderSim == null)
            {
                return;
            }

            _ladderSim.ScanOnce(LadderSimulator.DefaultScanMs);
            _ladderScanCount = _ladderSim.ScanCount;
            RefreshLadderUi();
        }

        private void LadderStepButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladder == null)
            {
                MessageBox.Show(this, "还没有梯形图,先生成一张。", "没有内容", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            ScanLadder();
        }

        private void LadderRunButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladder == null)
            {
                MessageBox.Show(this, "还没有梯形图,先生成一张。", "没有内容", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_ladderRunning)
            {
                StopLadderScan();
            }
            else
            {
                StartLadderScan();
            }
        }

        private void StartLadderScan()
        {
            if (_ladderTimer == null)
            {
                _ladderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                _ladderTimer.Tick += (sender, e) =>
                {
                    if (_ladder != null)
                    {
                        ScanLadder();
                    }
                };
            }

            _ladderRunning = true;
            _ladderTimer.Start();
            LadderRunButton.Content = "暂停";
            LadderScanText.Text = "连续扫描中(100ms/周期)";
        }

        private void StopLadderScan()
        {
            _ladderRunning = false;
            if (_ladderTimer != null)
            {
                _ladderTimer.Stop();
            }

            if (LadderRunButton != null)
            {
                LadderRunButton.Content = "连续扫描";
            }

            if (LadderScanText != null)
            {
                LadderScanText.Text = _ladderScanCount == 0 ? "未开始扫描" : ("已扫描 " + _ladderScanCount + " 个周期");
            }
        }

        private void LadderResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladder == null || _ladderSim == null)
            {
                return;
            }

            StopLadderScan();
            _ladderSim.Reset();
            _ladderSim.ScanOnce(0);
            _ladderScanCount = _ladderSim.ScanCount;
            RefreshLadderUi();
        }

        /// <summary>扫描后统一刷新:画布能流、状态灯、数值、输出清单、扫描次数。</summary>
        private void RefreshLadderUi()
        {
            RenderLadder();

            foreach (KeyValuePair<string, Ellipse> pair in _ladderLamps)
            {
                bool value = GetLadderValue(pair.Key);
                pair.Value.Fill = value ? BrushFrom(0x2E, 0x9E, 0x4F) : BrushFrom(0xD6, 0xDB, 0xE2);
                pair.Value.Stroke = value ? BrushFrom(0x2E, 0x9E, 0x4F) : BrushFrom(0xB9, 0xC0, 0xCA);
            }

            foreach (LadderNumberBinding binding in _ladderNumbers)
            {
                if (binding.Display != null)
                {
                    binding.Display.Text = CurrentValueText(binding.Name, binding.Kind);
                }

                // 用户正在输入时不要抢他的文字
                if (binding.Input != null && !binding.Input.IsKeyboardFocusWithin)
                {
                    binding.Input.Text = InputValueText(binding.Name, binding.Kind);
                }
            }

            if (_ladder != null && !_ladderRunning)
            {
                LadderScanText.Text = _ladderScanCount == 0 ? "未开始扫描" : ("已扫描 " + _ladderScanCount + " 个周期");
            }

            if (_ladder == null)
            {
                LadderOutputText.Text = "生成梯形图后,这里会列出输出状态。";
                return;
            }

            StringBuilder output = new StringBuilder();
            foreach (LadderRung rung in _ladder.Rungs)
            {
                string part = DescribeRung(rung);
                if (part.Length == 0)
                {
                    continue;
                }

                if (output.Length > 0)
                {
                    output.Append("    ");
                }

                output.Append(part);
            }

            LadderOutputText.Text = output.Length == 0 ? "这张图没有输出变量。" : "输出:" + output;
        }

        private string DescribeRung(LadderRung rung)
        {
            if (_ladderSim == null || rung == null)
            {
                return string.Empty;
            }

            string action = (rung.Action ?? "coil").ToLowerInvariant();
            if (!LadderProgram.IsSupportedAction(action))
            {
                return string.IsNullOrWhiteSpace(rung.Out) ? string.Empty : rung.Out + " = 未支持";
            }

            if (action == "ton" || action == "tof" || action == "tp" || action == "tonr")
            {
                LadderTimerState timer = _ladderSim.Timer(InstanceFor(rung));
                double et = timer == null ? 0 : timer.Et;
                bool q = GetLadderValue(rung.Out);
                return rung.Instance + ": Q=" + (q ? "TRUE" : "FALSE") +
                       "  ET=" + LadderSimulator.FormatDuration(et) +
                       " / " + _ladderSim.PresetText(rung);
            }

            if (action == "ctu" || action == "ctd" || action == "ctud")
            {
                LadderCounterState counter = _ladderSim.Counter(InstanceFor(rung));
                double cv = counter == null ? 0 : counter.Cv;
                bool q = GetLadderValue(rung.Out);
                return rung.Instance + ": CV=" + LadderSimulator.FormatCount(cv) +
                       " / " + _ladderSim.PresetText(rung) +
                       "  Q=" + (q ? "TRUE" : "FALSE");
            }

            if (action == "rtrig" || action == "ftrig")
            {
                return rung.Instance + ": Q=" + (GetLadderValue(rung.Out) ? "TRUE" : "FALSE");
            }

            if (LadderProgram.IsValueAction(action))
            {
                return string.IsNullOrWhiteSpace(rung.Out)
                    ? string.Empty
                    : rung.Out + " = " + _ladderSim.Describe(rung.Out);
            }

            return string.IsNullOrWhiteSpace(rung.Out)
                ? string.Empty
                : rung.Out + " = " + (GetLadderValue(rung.Out) ? "TRUE" : "FALSE");
        }

        private static string InstanceFor(LadderRung rung)
        {
            string instance = (rung.Instance ?? string.Empty).Replace("\"", string.Empty).Trim();
            return instance.Length == 0 ? "T1" : instance;
        }

        private void LadderCopySclButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladder == null)
            {
                MessageBox.Show(this, "还没有梯形图,先生成一张。", "没有内容", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                Clipboard.SetText(_ladder.ToScl());
                LadderStatusText.Text = "SCL 已复制到剪贴板。";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "复制失败:" + ex.Message, "复制失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>变量表按需复制:多选 Ctrl+C 只复制选中的行,右键菜单只针对命中的那一行。</summary>
        private void InitializeLadderTagCopy()
        {
            LadderTagList.SelectionMode = SelectionMode.Extended;

            ContextMenu menu = new ContextMenu();
            menu.Items.Add(CreateTagMenu("复制此行", CopyHitTagRow));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateTagMenu("复制名称", () => CopyHitTagField(t => t.Name)));
            menu.Items.Add(CreateTagMenu("复制地址", () => CopyHitTagField(t => t.Address)));
            menu.Items.Add(CreateTagMenu("复制类型", () => CopyHitTagField(t => t.Type)));
            menu.Items.Add(CreateTagMenu("复制说明", () => CopyHitTagField(t => t.Comment)));

            LadderTagList.ContextMenu = menu;
            LadderTagList.PreviewKeyDown += LadderTagList_PreviewKeyDown;
            LadderTagList.ContextMenuOpening += LadderTagList_ContextMenuOpening;
        }

        private static MenuItem CreateTagMenu(string header, Action action)
        {
            MenuItem item = new MenuItem();
            item.Header = header;
            item.Click += (sender, e) => action();
            return item;
        }

        private LadderTag _ladderTagMenuRow;

        private void LadderTagList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            _ladderTagMenuRow = FindLadderTag(e.OriginalSource as DependencyObject);
            if (_ladderTagMenuRow == null)
            {
                // 右键点在空白处或表头上,不弹菜单
                e.Handled = true;
            }
        }

        /// <summary>从命中的元素往上找到所属的 ListViewItem,取出这一行的变量。</summary>
        private static LadderTag FindLadderTag(DependencyObject source)
        {
            DependencyObject node = source;
            while (node != null && !(node is ListViewItem))
            {
                DependencyObject parent = null;
                if (node is Visual || node is System.Windows.Media.Media3D.Visual3D)
                {
                    parent = VisualTreeHelper.GetParent(node);
                }

                if (parent == null)
                {
                    parent = LogicalTreeHelper.GetParent(node);
                }

                node = parent;
            }

            return node == null ? null : ((ListViewItem)node).DataContext as LadderTag;
        }

        private void LadderTagList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.C || (Keyboard.Modifiers & ModifierKeys.Control) == 0)
            {
                return;
            }

            List<LadderTag> tags = new List<LadderTag>();
            foreach (object item in LadderTagList.SelectedItems)
            {
                LadderTag tag = item as LadderTag;
                if (tag != null)
                {
                    tags.Add(tag);
                }
            }

            CopyTagRows(tags);
            e.Handled = true;
        }

        private void CopyHitTagRow()
        {
            if (_ladderTagMenuRow == null)
            {
                return;
            }

            List<LadderTag> tags = new List<LadderTag>();
            tags.Add(_ladderTagMenuRow);
            CopyTagRows(tags);
        }

        private void CopyHitTagField(Func<LadderTag, string> selector)
        {
            if (_ladderTagMenuRow == null)
            {
                return;
            }

            string value = selector(_ladderTagMenuRow) ?? string.Empty;
            try
            {
                if (value.Length == 0)
                {
                    Clipboard.Clear();
                    LadderStatusText.Text = "这一行该列是空的,没有内容可复制。";
                    return;
                }

                Clipboard.SetText(value);
                LadderStatusText.Text = "已复制:" + value;
            }
            catch (Exception ex)
            {
                LadderStatusText.Text = "复制失败:" + ex.Message;
            }
        }

        /// <summary>选中的行按「名称\t地址\t类型\t说明」拼成 TSV,行间用 \n。</summary>
        private void CopyTagRows(List<LadderTag> tags)
        {
            if (tags == null || tags.Count == 0)
            {
                LadderStatusText.Text = "没有选中行,按住 Ctrl 点选或拖选几行再复制。";
                return;
            }

            StringBuilder sb = new StringBuilder();
            foreach (LadderTag tag in tags)
            {
                if (sb.Length > 0)
                {
                    sb.Append('\n');
                }

                sb.Append(CleanTsvField(tag.Name)).Append('\t');
                sb.Append(CleanTsvField(tag.Address)).Append('\t');
                sb.Append(CleanTsvField(tag.Type)).Append('\t');
                sb.Append(CleanTsvField(tag.Comment));
            }

            try
            {
                Clipboard.SetText(sb.ToString());
                LadderStatusText.Text = "已复制 " + tags.Count + " 行。";
                Log("变量表已复制 " + tags.Count + " 行");
            }
            catch (Exception ex)
            {
                LadderStatusText.Text = "复制失败:" + ex.Message;
            }
        }

        /// <summary>字段里如果混进制表符/换行,压成空格,免得 TSV 列错位。</summary>
        private static string CleanTsvField(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        private async void LadderToWriteButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladder == null)
            {
                MessageBox.Show(this, "还没有梯形图,先生成一张。", "没有内容", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 梯形图里的符号要先在 PLC 变量表里存在,写进项目才编译得过
            if (!_ladderTagsWritten && _sessionHolder != null && PlcBox.SelectedItem is string)
            {
                MessageBoxResult answer = MessageBox.Show(this,
                    "这张梯形图的变量还没写进 PLC 变量表,现在先写吗?\n\n" +
                    "点「是」:按变量名/类型/地址建好 I/Q/M/MW 变量,再转到编写页;\n" +
                    "点「否」:直接转到编写页,变量表需要你自己在博途里建。",
                    "要先写变量表吗", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Yes)
                {
                    await WriteLadderTagsAsync();
                }
            }

            SclPreviewBox.Text = _ladder.ToScl();
            SyncTutorCode(true);
            _lastCompileOk = false;
            _tagTableCreated = _ladderTagsWritten;
            NavWrite.IsChecked = true;
            SetHint("已把梯形图转成 SCL(" + (_ladder.HasInstances ? "FB_Ladder" : "FC_Ladder") +
                    "),确认后点\"写入 PLC 并编译\"。");
        }

        private async void LadderTagTableButton_Click(object sender, RoutedEventArgs e)
        {
            if (_ladder == null)
            {
                MessageBox.Show(this, "还没有梯形图,先生成一张。", "没有内容",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_sessionHolder == null || !(PlcBox.SelectedItem is string))
            {
                MessageBox.Show(this,
                    "请先从「项目」页打开项目并选择 PLC。\n没有博途时也可以点「复制 SCL」,变量表在博途里手工建。",
                    "还没有连接项目", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            await WriteLadderTagsAsync();
        }

        /// <summary>
        /// 把梯形图的 tags 按名称/类型/地址写进 PLC 变量表;
        /// AI 漏写的变量按用途补 Bool/Int 和地址,并在结果里明确标出来。
        /// </summary>
        private async Task<bool> WriteLadderTagsAsync()
        {
            string plcName = PlcBox.SelectedItem as string;
            if (_ladder == null || _sessionHolder == null || string.IsNullOrEmpty(plcName))
            {
                return false;
            }

            LadderTagPlan plan = BuildLadderTagPlan();
            if (plan.Specs.Count == 0)
            {
                StringBuilder none = new StringBuilder();
                none.AppendLine("这张梯形图没有能写进变量表的变量。");
                AppendLadderTagIssues(none, plan);
                MessageBox.Show(this, none.ToString(), "没有可写入的变量",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }

            LadderTagTableButton.IsEnabled = false;
            try
            {
                int created = await Task.Run(() => Session.CreateTags(plcName, "PLC变量", plan.Specs, Log));
                _ladderTagsWritten = true;
                _tagTableCreated = true;

                StringBuilder builder = new StringBuilder();
                builder.AppendLine("PLC 变量表:本次新增 " + created + " 个(共 " + plan.Specs.Count + " 个)。");
                foreach (PlcTagSpec spec in plan.Specs)
                {
                    builder.AppendLine("  " + spec.Name + " : " + spec.DataType + " @ " + spec.Address);
                }

                AppendLadderTagIssues(builder, plan);
                builder.AppendLine();
                builder.AppendLine("下一步:点「去写入 PLC」,把 SCL 放到编写页再写入并编译。");

                MessageBox.Show(this, builder.ToString(), "变量表已写入",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                LadderStatusText.Text = "变量表已写入 " + created + " 个变量。";
                SetHint("PLC 变量表已按梯形图变量写入。");
                return true;
            }
            catch (Exception ex)
            {
                Log("错误: " + ex.Message);
                MessageBox.Show(this, "生成变量表失败:" + ex.Message, "写入失败",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            finally
            {
                LadderTagTableButton.IsEnabled = PlcBox.Items.Count > 0;
            }
        }

        private static void AppendLadderTagIssues(StringBuilder builder, LadderTagPlan plan)
        {
            if (plan.Notes.Count > 0)
            {
                builder.AppendLine();
                builder.AppendLine("自动补的(变量表里原来没有):");
                foreach (string note in plan.Notes)
                {
                    builder.AppendLine("  " + note);
                }
            }

            if (plan.Skipped.Count > 0)
            {
                builder.AppendLine();
                builder.AppendLine("未写入:");
                foreach (string skip in plan.Skipped)
                {
                    builder.AppendLine("  " + skip);
                }
            }
        }

        private sealed class LadderTagPlan
        {
            public List<PlcTagSpec> Specs { get; } = new List<PlcTagSpec>();
            public List<string> Notes { get; } = new List<string>();
            public List<string> Skipped { get; } = new List<string>();
        }

        private sealed class LadderTagDraft
        {
            public string Name { get; set; }
            public string Type { get; set; }
            public string Address { get; set; }
        }

        /// <summary>先把 tags 里写死的地址占住,再给漏写的变量补类型和地址,避免两条变量撞在同一个地址上。</summary>
        private LadderTagPlan BuildLadderTagPlan()
        {
            LadderTagPlan plan = new LadderTagPlan();
            AddressAllocator inputs = new AddressAllocator("I0.0", "I");
            AddressAllocator outputs = new AddressAllocator("Q0.0", "Q");
            // M 区的位、字、双字共用一个分配器,避免 MW0 和 M0.3 落在同一块存储上
            AddressAllocator memory = new AddressAllocator("MW0", "M");

            List<LadderTagDraft> drafts = new List<LadderTagDraft>();
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> usedAddresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (LadderTag tag in _ladder.Tags)
            {
                string name = CleanLadderTagText(tag.Name);
                if (name.Length == 0)
                {
                    continue;
                }

                if (!names.Add(name))
                {
                    plan.Skipped.Add(name + "(变量名重复)");
                    continue;
                }

                string type = NormalizeLadderTagType(tag.Type);
                if (type == null)
                {
                    plan.Skipped.Add(name + "(类型 " + (tag.Type ?? "空") + " 不支持自动建表)");
                    continue;
                }

                string address = NormalizeLadderTagAddress(tag.Address);
                if (address.Length > 0)
                {
                    if (!IsPlcArea(address))
                    {
                        plan.Skipped.Add(name + "(地址 " + address + " 不是 I/Q/M)");
                        continue;
                    }

                    if (!usedAddresses.Add(address))
                    {
                        plan.Skipped.Add(name + "(地址 " + address + " 已被别的变量占用)");
                        continue;
                    }

                    inputs.Reserve(address);
                    outputs.Reserve(address);
                    memory.Reserve(address);
                }

                drafts.Add(new LadderTagDraft { Name = name, Type = type, Address = address });
            }

            HashSet<string> outputNames = CollectLadderOutputNames();
            HashSet<string> intNames = CollectLadderIntNames();
            foreach (string raw in CollectTagNames())
            {
                string name = CleanLadderTagText(raw);
                if (name.Length == 0 || names.Contains(name))
                {
                    continue;
                }

                names.Add(name);
                string type = intNames.Contains(name) ? "Int" : "Bool";
                drafts.Add(new LadderTagDraft { Name = name, Type = type, Address = string.Empty });
                plan.Notes.Add(name + " 没在 tags 里声明,已按 " + type + " 自动补地址");
            }

            foreach (LadderTagDraft draft in drafts)
            {
                string address = draft.Address;
                if (address.Length == 0)
                {
                    if (draft.Type == "Bool")
                    {
                        address = outputNames.Contains(draft.Name) ? outputs.NextBool() : inputs.NextBool();
                    }
                    else if (draft.Type == "Int" || draft.Type == "Word")
                    {
                        address = memory.NextWord();
                    }
                    else if (draft.Type == "DInt" || draft.Type == "DWord" || draft.Type == "Real" || draft.Type == "Time")
                    {
                        address = memory.NextDWord();
                    }
                    else
                    {
                        plan.Skipped.Add(draft.Name + "(类型 " + draft.Type + " 无法自动分配地址)");
                        continue;
                    }
                }

                plan.Specs.Add(new PlcTagSpec { Name = draft.Name, DataType = draft.Type, Address = address });
            }

            return plan;
        }

        private HashSet<string> CollectLadderOutputNames()
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LadderRung rung in _ladder.Rungs)
            {
                string name = CleanLadderTagText(rung.Out);
                if (name.Length > 0)
                {
                    names.Add(name);
                }
            }

            return names;
        }

        /// <summary>比较、CV 输出用到的变量必须是数值型,自动补地址时按 Int 处理。</summary>
        private HashSet<string> CollectLadderIntNames()
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LadderRung rung in _ladder.Rungs)
            {
                CollectLadderOperandName(rung.CvOut, names);
                CollectLadderCompareNames(rung.Logic, names);
                CollectLadderCompareNames(rung.ResetLogic, names);
            }

            return names;
        }

        private static void CollectLadderCompareNames(LadderLogic logic, HashSet<string> names)
        {
            if (logic == null)
            {
                return;
            }

            string type = (logic.Type ?? string.Empty).ToLowerInvariant();
            if (type == "series" || type == "parallel")
            {
                foreach (LadderLogic item in logic.Items)
                {
                    CollectLadderCompareNames(item, names);
                }

                return;
            }

            if (type == "compare")
            {
                CollectLadderOperandName(logic.Left, names);
                CollectLadderOperandName(logic.Right, names);
            }
        }

        private static void CollectLadderOperandName(string operand, HashSet<string> names)
        {
            string text = CleanLadderTagText(operand);
            if (text.Length == 0 || LadderSimulator.IsLiteral(text))
            {
                return;
            }

            names.Add(text);
        }

        private static string CleanLadderTagText(string text)
        {
            return (text ?? string.Empty).Trim().Trim('"').Trim();
        }

        private static string NormalizeLadderTagType(string type)
        {
            string text = (type ?? string.Empty).Trim().ToLowerInvariant();
            if (text.Length == 0 || text == "bool" || text == "bit" || text == "x")
            {
                return "Bool";
            }

            switch (text)
            {
                case "dint": return "DInt";
                case "int":
                case "sint":
                case "usint":
                case "int16":
                    return "Int";
                case "word": return "Word";
                case "dword": return "DWord";
                case "real":
                case "float":
                    return "Real";
                case "time":
                case "s5time":
                    return "Time";
                default: return null;
            }
        }

        private static string NormalizeLadderTagAddress(string address)
        {
            string text = (address ?? string.Empty).Trim().Trim('"').Trim().TrimStart('%').Trim();
            if (text.Length == 0)
            {
                return string.Empty;
            }

            char area = char.ToUpperInvariant(text[0]);
            string rest = text.Substring(1);
            if (rest.Length > 0 && (rest[0] == 'w' || rest[0] == 'b' || rest[0] == 'd'))
            {
                rest = char.ToUpperInvariant(rest[0]) + rest.Substring(1);
            }

            return area + rest;
        }

        private static bool IsPlcArea(string address)
        {
            if (string.IsNullOrEmpty(address))
            {
                return false;
            }

            char area = char.ToUpperInvariant(address[0]);
            return area == 'I' || area == 'Q' || area == 'M';
        }

        /// <summary>把整张梯形图重画一遍;能流导通时导线和符号显示成绿色。</summary>
        private void RenderLadder()
        {
            if (_ladderEditing)
            {
                LadderEmptyHint.Visibility = Visibility.Collapsed;
                LadderEditorCanvas.Refresh();
                return;
            }

            if (_ladder == null || _ladder.Rungs.Count == 0)
            {
                LadderEmptyHint.Visibility = Visibility.Visible;
                LadderCanvas.SetData(null, _ladderSim);
                return;
            }

            LadderEmptyHint.Visibility = Visibility.Collapsed;
            LadderCanvas.SetData(_ladder, _ladderSim);
        }

        private bool GetLadderValue(string tag)
        {
            return _ladderSim != null && _ladderSim.GetBool(tag);
        }

        private static SolidColorBrush BrushFrom(byte r, byte g, byte b)
        {
            return new SolidColorBrush(Color.FromRgb(r, g, b));
        }

        /// <summary>逐行讲解左侧代码(学员可能改过),结果替换到陪学面板。</summary>
        private async Task ExplainCurrentCodeAsync()
        {
            string scl = GetTutorCode();
            if (string.IsNullOrWhiteSpace(scl))
            {
                return;
            }

            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return;
            }

            ExplainButton.IsEnabled = false;
            SetHint("正在逐行讲解这段代码...");
            string knowledgeContext = BuildTutorContext();
            try
            {
                string text = await Task.Run(() => LlmClient.ExplainScl(scl, config, knowledgeContext));
                ReplaceTutorChat(text);
            }
            catch (Exception ex)
            {
                AppendTutor("讲解失败:" + ex.Message);
            }
            finally
            {
                ExplainButton.IsEnabled = true;
            }
        }

        private async Task AskTutorAsync(string question)
        {
            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return;
            }

            AskButton.IsEnabled = false;
            IdeaButton.IsEnabled = false;
            AppendTutorMessage("user", question);
            try
            {
                string scl = GetTutorCode();
                string knowledgeContext = BuildTutorContext();
                string answer = await Task.Run(() => LlmClient.AskTutor(question, scl, config, knowledgeContext));
                AppendTutorMessage("assistant", answer);
            }
            catch (Exception ex)
            {
                AppendTutor("回答失败:" + ex.Message);
            }
            finally
            {
                AskButton.IsEnabled = true;
                IdeaButton.IsEnabled = true;
            }
        }

        private void ExplainButton_Click(object sender, RoutedEventArgs e)
        {
            _ = ExplainCurrentCodeAsync();
        }

        /// <summary>左边还是不是没动过的空白练习模板。</summary>
        private static bool IsExerciseTemplate(string text)
        {
            string trimmed = text.Trim();
            return trimmed == TutorExerciseTemplate.Trim()
                || trimmed == TutorFcTemplate.Trim()
                || trimmed == TutorDbTemplate.Trim()
                || trimmed == TutorObTemplate.Trim();
        }

        /// <summary>按当前这一课选空白模板:FC 课给 FC,DB 课给 DB,OB 课给 OB,其余给 FB。</summary>
        private static string PickExerciseTemplate(Lesson lesson, out string kind)
        {
            kind = "FB 功能块(FUNCTION_BLOCK)";
            if (lesson == null)
            {
                return TutorExerciseTemplate;
            }

            string key = (lesson.Group ?? string.Empty) + " " + (lesson.Title ?? string.Empty);
            if (key.Contains("FC"))
            {
                kind = "FC 函数(FUNCTION)";
                return TutorFcTemplate;
            }

            if (key.Contains("FB"))
            {
                return TutorExerciseTemplate;
            }

            if (key.Contains("DB") || key.Contains("数据块"))
            {
                kind = "全局数据块(DATA_BLOCK)";
                return TutorDbTemplate;
            }

            if (key.Contains("OB") || key.Contains("中断") || key.Contains("启动"))
            {
                kind = "组织块(ORGANIZATION_BLOCK)";
                return TutorObTemplate;
            }

            return TutorExerciseTemplate;
        }

        /// <summary>出一道练习题,题目显示在面板里,学员自己在左侧预览框写代码。</summary>
        private async void ExerciseButton_Click(object sender, RoutedEventArgs e)
        {
            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return;
            }

            string topic = PromptBox.Text.Trim();
            Lesson lesson = LessonList.SelectedItem as Lesson;
            string template = PickExerciseTemplate(lesson, out string kind);
            if (topic.Length == 0 && lesson != null)
            {
                // 没写主题就按入门页当前这一课出题,和课程顺序对齐
                topic = lesson.Title + "(" + lesson.BookRef + ")";
            }

            if (topic.Length > 0)
            {
                topic += "\n块类型:" + kind + "(请按这个块类型出题)";
            }

            ExerciseButton.IsEnabled = false;
            SetHint("正在出题...");
            string knowledgeContext = BuildTutorContext();
            try
            {
                string exercise = await Task.Run(() => LlmClient.MakeExercise(topic, config, knowledgeContext));
                _currentExercise = exercise;

                // 清空左侧并放入空模板,学员直接在左边写答案
                _lastTutorCode = string.Empty;
                TutorCodeBox.Text = template;
                TutorCodeBox.Focus();
                TutorCodeBox.CaretIndex = TutorCodeBox.Text.Length;

                ReplaceTutorChat(exercise + Environment.NewLine + Environment.NewLine +
                    "题目在上面。请在左侧空白模板里写代码,写完后点「批改」,我不会直接给你答案。");
            }
            catch (Exception ex)
            {
                AppendTutor("出题失败:" + ex.Message);
            }
            finally
            {
                ExerciseButton.IsEnabled = true;
            }
        }

        /// <summary>批改左侧代码:结论、逐条问题、改进建议、评分。</summary>
        private async void ReviewButton_Click(object sender, RoutedEventArgs e)
        {
            string scl = GetTutorCode();
            if (string.IsNullOrWhiteSpace(scl) || IsExerciseTemplate(scl))
            {
                MessageBox.Show(this, "先在左侧写你的代码(点「出题」会给出空白模板),再点「批改」。", "还没有代码",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return;
            }

            ReviewButton.IsEnabled = false;
            SetHint("正在批改代码...");
            AppendTutor("【批改】正在检查你写的代码...");
            string knowledgeContext = BuildTutorContext();
            try
            {
                string review = await Task.Run(() => LlmClient.ReviewScl(_currentExercise, scl, config, knowledgeContext));
                ReplaceTutorChat(review);
            }
            catch (Exception ex)
            {
                AppendTutor("批改失败:" + ex.Message);
            }
            finally
            {
                ReviewButton.IsEnabled = true;
            }
        }

        /// <summary>只讲思路不给完整代码,适合在动手之前用。</summary>
        private void IdeaButton_Click(object sender, RoutedEventArgs e)
        {
            string prompt = PromptBox.Text.Trim();
            if (prompt.Length == 0)
            {
                MessageBox.Show(this, "先在 ② 里写清要实现的功能,再点「要思路」。", "缺少需求",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _ = AskTutorAsync(
                "先不要给完整代码。请针对下面这个需求讲实现思路:" +
                "需要哪些变量、用哪种结构(自锁/互锁/定时/边沿检测),以及最容易写错的地方。\n\n需求:" + prompt);
        }

        private void AskButton_Click(object sender, RoutedEventArgs e)
        {
            string question = TutorInputBox.Text.Trim();
            if (question.Length == 0)
            {
                return;
            }

            TutorInputBox.Clear();
            _ = AskTutorAsync(question);
        }

        private void TutorInputBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers == ModifierKeys.Shift)
            {
                return;
            }

            e.Handled = true;
            AskButton_Click(sender, e);
        }

        /// <summary>取当前 AI 配置;未配置时先弹设置窗,用户取消则返回 null。</summary>
        private LlmConfig GetLlmConfig()
        {
            if (!_settings.IsConfigured && !ShowSettings(true))
            {
                return null;
            }

            return new LlmConfig
            {
                BaseUrl = _settings.BaseUrl,
                Model = _settings.Model,
                ApiKey = _settings.ApiKey
            };
        }

        /// <summary>陪学对话:默认按 AI 回复追加一条气泡。</summary>
        private void AppendTutor(string text)
        {
            AppendTutorMessage("assistant", text);
        }

        private void AppendTutorMessage(string role, string text)
        {
            ChatView.AddMessage(TutorChatPanel, TutorChatScroll, role, text, DateTime.Now.ToString("HH:mm"),
                CopyChatText, null);
        }

        /// <summary>讲解 / 出题 / 批改是一次性结果,替换整个对话区。</summary>
        private void ReplaceTutorChat(string text)
        {
            if (TutorChatPanel == null)
            {
                return;
            }

            TutorChatPanel.Children.Clear();
            TutorChatPanel.Tag = null;
            AppendTutorMessage("assistant", text);
        }

        private void ShowTutorEmpty()
        {
            ChatView.ShowEmpty(TutorChatPanel, "还没有内容",
                "点「讲解代码」「要思路」「出题」,或直接在下面提问。");
        }

        private void TutorInputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (TutorInputHint != null)
            {
                TutorInputHint.Visibility = TutorInputBox.Text.Length == 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        /// <summary>复制气泡里的原文,和全能 AI 页的「复制」一致。</summary>
        private void CopyChatText(string text)
        {
            try
            {
                Clipboard.SetText(text ?? string.Empty);
                SetHint("已复制到剪贴板。");
            }
            catch (Exception ex)
            {
                SetHint("复制失败:" + ex.Message);
            }
        }

        private async void ExecuteButton_Click(object sender, RoutedEventArgs e)
        {
            string plcName = PlcBox.SelectedItem as string;
            if (_sessionHolder == null || string.IsNullOrEmpty(plcName))
            {
                MessageBox.Show(this, "请先打开项目并选择 PLC。", "还没有连接项目", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (string.IsNullOrWhiteSpace(SclPreviewBox.Text))
            {
                MessageBox.Show(this, "还没有 SCL 代码,请先点\"生成 SCL 代码\"或在预览框里手写。", "缺少代码", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            bool save = SaveCheckBox.IsChecked == true;
            if (save)
            {
                MessageBoxResult confirm = MessageBox.Show(this,
                    "即将把代码写入项目并【保存项目文件】:\n" + ProjectPathBox.Text.Trim() +
                    "\n\n保存后无法通过本工具撤销,是否继续?",
                    "确认写入并保存", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            // 控件只能在 UI 线程访问,先把文本取出来再交给后台线程
            string scl = SclPreviewBox.Text;
            ExecuteButton.IsEnabled = false;
            GenerateButton.IsEnabled = false;
            SetHint("正在写入 PLC 并编译...");

            // 没配置 AI 接口时(比如手写代码)不做自动修正
            bool canRepair = _settings.IsConfigured;
            int maxRepairRounds = canRepair ? 2 : 0;   // 失败后最多让 AI 依据报错自动修正两次
            LlmConfig config = canRepair
                ? new LlmConfig { BaseUrl = _settings.BaseUrl, Model = _settings.Model, ApiKey = _settings.ApiKey }
                : null;
            string lastError = null;
            CompileReport result = null;

            try
            {
                for (int round = 0; round <= maxRepairRounds; round++)
                {
                    if (round > 0)
                    {
                        Log("第 " + round + " 次修正:把 TIA 报错交回 AI ...");
                        SetHint("正在按编译错误自动修正(第 " + round + " 次)...");

                        string repairedPath = await Task.Run(() => LlmClient.RepairScl(scl, lastError, _outputDir, config));
                        scl = await Task.Run(() => File.ReadAllText(repairedPath));
                        SclPreviewBox.Text = scl;
                        SyncTutorCode(true);

                        // 先删掉上一版生成的同名块,否则重新导入会撞块名
                        string blockName = Path.GetFileNameWithoutExtension(repairedPath);
                        await Task.Run(() => Session.DeleteBlock(blockName, plcName, Log));
                    }

                    string sclPath = await Task.Run(() => WritePreviewToDisk(scl));
                    try
                    {
                        result = await Task.Run(() =>
                        {
                            Session.ImportAndGenerate(sclPath, plcName, Log);
                            return Session.Compile(plcName, Log);
                        });

                        if (result.ErrorCount == 0)
                        {
                            break;
                        }

                        lastError = DescribeCompileErrors(result);
                    }
                    catch (Exception ex)
                    {
                        lastError = ex.Message;
                    }

                    Log("本次未通过:" + lastError);
                }

                if (result != null && result.ErrorCount == 0)
                {
                    _lastCompileOk = true;
                    if (save)
                    {
                        await Task.Run(() => Session.Save(Log));
                    }
                    else
                    {
                        Log("未勾选保存,只在内存中修改,关闭博途后会恢复。");
                    }

                    await Task.Run(() => Session.ListBlocks(plcName, Log));
                    SetHint("编译结果:" + result.State + "(错误 0,警告 " + result.WarningCount + ")" +
                            (save ? " · 项目已保存" : " · 未保存项目"));
                }
                else
                {
                    _lastCompileOk = false;
                    SetHint("自动修正 " + maxRepairRounds + " 次后仍未通过,详见日志。");
                    MessageBox.Show(this,
                        "AI 自动修正 " + maxRepairRounds + " 次后仍未通过编译。\n\n" +
                        "最后一次的错误已写在下方日志里,你也可以直接改预览框中的代码再试。",
                        "编译未通过", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                SetHint("写入失败。");
                Log("错误: " + ex.Message);
                MessageBox.Show(this, ex.Message, "写入失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                ExecuteButton.IsEnabled = true;
                GenerateButton.IsEnabled = true;
                // 编译完成后再读一次,让项目概览里的"已编译/有改动"跟着更新
                RefreshOverview();
            }
        }

        private async void ListBlocksButton_Click(object sender, RoutedEventArgs e)
        {
            string plcName = PlcBox.SelectedItem as string;
            if (_sessionHolder == null || string.IsNullOrEmpty(plcName))
            {
                return;
            }

            ListBlocksButton.IsEnabled = false;
            try
            {
                await Task.Run(() => Session.ListBlocks(plcName, Log));
            }
            catch (Exception ex)
            {
                Log("错误: " + ex.Message);
            }
            finally
            {
                ListBlocksButton.IsEnabled = true;
            }
        }

        /// <summary>把预览框里的 SCL 落盘,块名从源码里解析,确保用户手改后仍按正确文件名导入。</summary>
        private string WritePreviewToDisk(string scl)
        {
            string blockName = LlmClient.DetectBlockName(scl);
            if (string.IsNullOrWhiteSpace(blockName))
            {
                throw new InvalidOperationException("无法从 SCL 中识别块名,请检查 FUNCTION / FUNCTION_BLOCK 声明是否正确。");
            }

            return WriteSclFile(blockName, scl);
        }

        /// <summary>把 SCL 落盘。首选 LocalAppData,不可写时退到系统临时目录。</summary>
        private string WriteSclFile(string blockName, string scl)
        {
            string[] candidates =
            {
                _outputDir,
                Path.Combine(Path.GetTempPath(), "TiaOpennessGenerated")
            };

            foreach (string dir in candidates)
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    string path = Path.Combine(dir, blockName + ".scl");
                    // 必须带 UTF-8 BOM:TIA 导入无 BOM 的文件时会按 ANSI 解析中文,导致语法错误
                    File.WriteAllText(path, FixBlockEndSemicolons(scl), new System.Text.UTF8Encoding(true));
                    Log("使用 SCL 文件: " + path);
                    return path;
                }
                catch (UnauthorizedAccessException)
                {
                    Log("目录不可写,改试下一个位置: " + dir);
                }
            }

            throw new InvalidOperationException("SCL 文件写不进去,请检查磁盘权限或杀毒软件的文件夹保护。");
        }

        /// <summary>
        /// SCL 里块结束关键字后面不能带分号(END_FUNCTION_BLOCK; 会报"设定值";"无效")。
        /// AI 偶尔会照着示例多写一个,落盘前统一去掉,避免整段代码白导一次。
        /// </summary>
        private static string FixBlockEndSemicolons(string scl)
        {
            if (string.IsNullOrEmpty(scl))
            {
                return scl;
            }

            return System.Text.RegularExpressions.Regex.Replace(
                scl,
                @"(?im)^(\s*(?:END_FUNCTION_BLOCK|END_FUNCTION|END_ORGANIZATION_BLOCK|END_DATA_BLOCK|END_TYPE))\s*;(\s*(?://.*)?)$",
                "$1$2");
        }

        /// <summary>把编译结果里的错误汇总成一段文本,用于回喂给 AI 修正。</summary>
        private static string DescribeCompileErrors(CompileReport result)
        {
            StringBuilder builder = new StringBuilder();
            foreach (CompileMessage message in result.Messages)
            {
                if (!string.Equals(message.State.ToString(), "Error", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string where = string.IsNullOrEmpty(message.Path) ? string.Empty : message.Path + ": ";
                builder.AppendLine(where + message.Description);
            }

            return builder.Length == 0
                ? "编译报告 " + result.ErrorCount + " 个错误,但没有返回具体信息。"
                : builder.ToString();
        }

        // ------------------------------------------------------------ 工程闭环

        /// <summary>按 SCL 里的 VAR_INPUT / VAR_OUTPUT 生成 PLC 变量表。</summary>
        private async void TagTableButton_Click(object sender, RoutedEventArgs e)
        {
            string plcName = PlcBox.SelectedItem as string;
            if (_sessionHolder == null || string.IsNullOrEmpty(plcName))
            {
                MessageBox.Show(this, "请先打开项目并选择 PLC。", "还没有连接项目",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string scl = SclPreviewBox.Text;
            if (string.IsNullOrWhiteSpace(scl))
            {
                MessageBox.Show(this, "还没有 SCL 代码。请先生成,或在预览框里手写。", "缺少代码",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SclProgram program;
            try
            {
                program = SclProgram.Parse(scl);
            }
            catch (SclParseException ex)
            {
                ShowCheckList("代码解析失败,无法生成变量表。\n第 " + ex.Line + " 行:" + ex.Message);
                return;
            }

            List<SclVarDecl> inputs = program.Declarations.InSection("Input");
            List<SclVarDecl> outputs = program.Declarations.InSection("Output");
            if (IsObOrDb(program.Declarations.BlockType))
            {
                ShowCheckList(string.Equals(program.Declarations.BlockType, "DATA_BLOCK", StringComparison.OrdinalIgnoreCase)
                    ? "这是全局数据块 DB,数据按 STRUCT 存在 DB 里,不需要生成 PLC 变量表。\n→ 怎么用:程序里写 \""
                      + program.Declarations.BlockName + "\".变量名 读写它。"
                    : "这是组织块 OB,不用 PLC 变量表;它的接口变量由系统/调用方给值。");
                return;
            }

            if (inputs.Count == 0 && outputs.Count == 0)
            {
                // 梯形图转出来的 SCL 变量是全局符号,不写在 VAR_INPUT / VAR_OUTPUT 里,
                // 直接把梯形图 tags 写进变量表,不再提示“不需要生成变量表”
                if (_ladder != null &&
                    string.Equals(scl.Trim(), _ladder.ToScl().Trim(), StringComparison.Ordinal))
                {
                    await WriteLadderTagsAsync();
                    return;
                }

                ShowCheckList("这段代码没有 VAR_INPUT / VAR_OUTPUT 变量,不需要生成变量表。");
                return;
            }

            AddressAllocator inputAllocator = new AddressAllocator(InputAddrBox.Text, "I");
            AddressAllocator outputAllocator = new AddressAllocator(OutputAddrBox.Text, "Q");
            List<PlcTagSpec> specs = new List<PlcTagSpec>();
            List<string> skipped = new List<string>();

            foreach (SclVarDecl decl in inputs)
            {
                PlcTagSpec spec = BuildTagSpec(decl, inputAllocator);
                if (spec == null)
                {
                    skipped.Add(decl.Name);
                }
                else
                {
                    specs.Add(spec);
                }
            }

            foreach (SclVarDecl decl in outputs)
            {
                PlcTagSpec spec = BuildTagSpec(decl, outputAllocator);
                if (spec == null)
                {
                    skipped.Add(decl.Name);
                }
                else
                {
                    specs.Add(spec);
                }
            }

            if (specs.Count == 0)
            {
                ShowCheckList("这些变量的类型暂时不支持自动建表:" + string.Join(", ", skipped.ToArray()));
                return;
            }

            TagTableButton.IsEnabled = false;
            try
            {
                int created = await Task.Run(() => Session.CreateTags(plcName, "PLC变量", specs, Log));
                _tagTableCreated = true;

                StringBuilder builder = new StringBuilder();
                builder.AppendLine("变量表:本次新增 " + created + " 个(共 " + specs.Count + " 个)。");
                foreach (PlcTagSpec spec in specs)
                {
                    builder.AppendLine("  " + spec.Name + " : " + spec.DataType + " @ " + spec.Address);
                }
                if (skipped.Count > 0)
                {
                    builder.AppendLine("未处理(类型不支持):" + string.Join(", ", skipped.ToArray()));
                }
                builder.AppendLine("下一步:点「生成 OB1 调用」,让这个块真的被执行。");
                ShowCheckList(builder.ToString());
                SetHint("PLC 变量表已生成。");
            }
            catch (Exception ex)
            {
                Log("错误: " + ex.Message);
                ShowCheckList("生成变量表失败:" + ex.Message);
            }
            finally
            {
                TagTableButton.IsEnabled = true;
            }
        }

        /// <summary>项目里没有 OB1 就新建一个并加调用;已有 OB1 只给可复制的代码,绝不清空用户程序。</summary>
        private async void Ob1Button_Click(object sender, RoutedEventArgs e)
        {
            string plcName = PlcBox.SelectedItem as string;
            if (_sessionHolder == null || string.IsNullOrEmpty(plcName))
            {
                MessageBox.Show(this, "请先打开项目并选择 PLC。", "还没有连接项目",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string scl = SclPreviewBox.Text;
            if (string.IsNullOrWhiteSpace(scl))
            {
                MessageBox.Show(this, "还没有 SCL 代码。", "缺少代码",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            SclDeclarations decls;
            try
            {
                decls = SclProgram.Parse(scl).Declarations;
            }
            catch (SclParseException ex)
            {
                ShowCheckList("代码解析失败。\n第 " + ex.Line + " 行:" + ex.Message);
                return;
            }

            if (string.IsNullOrWhiteSpace(decls.BlockName))
            {
                ShowCheckList("没有识别到块名,请检查 FUNCTION / FUNCTION_BLOCK 声明是否正确。");
                return;
            }

            if (IsObOrDb(decls.BlockType))
            {
                if (string.Equals(decls.BlockType, "DATA_BLOCK", StringComparison.OrdinalIgnoreCase))
                {
                    ShowCheckList("这是全局数据块 \"" + decls.BlockName + "\",只存数据。\n" +
                                  "→ 不需要 OB1 调用:程序里用 \"" + decls.BlockName + "\".变量名 直接读写它。");
                }
                else
                {
                    ShowCheckList("这是组织块 \"" + decls.BlockName + "\"(OB),它由 PLC 按类型自动调度。\n" +
                                  "→ 不需要 OB1 调用:" +
                                  (string.Equals(decls.BlockName, "Main", StringComparison.OrdinalIgnoreCase)
                                      ? "它本身就是 OB1(循环入口),每个扫描周期都会执行。"
                                      : "启动/循环中断/硬件中断 OB 到点就会被系统调用,不用写进 OB1。") +
                                  "\n如果想让别的 FB/FC 也被执行,把那些块的「OB1 调用」写好即可。");
                }
                return;
            }

            Ob1Button.IsEnabled = false;
            try
            {
                string existing = await Task.Run(() => Session.FindMainOb(plcName, Log));
                if (existing != null)
                {
                    ShowCheckList(BuildManualOb1Text(decls, existing));
                    Log("项目里已有 OB1,这里只给出调用代码,没有改动你的程序。");
                    return;
                }

                string source = BuildOb1Source(decls);
                Log("项目里没有 OB1,准备新建并加入调用。");
                string sclPath = await Task.Run(() => WriteSclFile("OB1_AI调用", source));
                await Task.Run(() => Session.ImportAndGenerate(sclPath, plcName, Log));
                CompileReport result = await Task.Run(() => Session.Compile(plcName, Log));

                if (result.ErrorCount == 0)
                {
                    _lastCompileOk = true;
                    if (SaveCheckBox.IsChecked == true)
                    {
                        await Task.Run(() => Session.Save(Log));
                    }
                    ShowCheckList("已新建 OB1 并加入调用,编译通过(错误 0)。\n\n" + source);
                    SetHint("OB1 已生成,块现在会被真正执行。");
                }
                else
                {
                    _lastCompileOk = false;
                    ShowCheckList("OB1 已写入,但编译没通过:" + result.ErrorCount + " 个错误,详见日志。" +
                                  "\n\n如果报的是变量找不到,请先点「生成 PLC 变量表」。");
                    SetHint("OB1 编译未通过,详见日志。");
                }
            }
            catch (Exception ex)
            {
                Log("错误: " + ex.Message);
                ShowCheckList("自动新建 OB1 失败:" + ex.Message +
                              "\n\n可以手动在博途里新建 OB1,然后把这段代码粘进去:\n\n" +
                              BuildManualOb1Text(decls, "待新建的 OB1"));
            }
            finally
            {
                Ob1Button.IsEnabled = true;
                RefreshOverview();
            }
        }

        /// <summary>写入前自检:每条都写清"是什么问题 + 该怎么改",能自动修的再交给 AI。</summary>
        private void CheckButton_Click(object sender, RoutedEventArgs e)
        {
            string report = BuildCheckReport(out bool hasProblem);
            _lastCheckReport = report;
            FixByAiButton.IsEnabled = hasProblem;
            ShowCheckList(report);
        }

        /// <summary>一条检查结果:Rank 0 不通过 / 1 要补 / 2 需人工确认 / 3 通过。</summary>
        private sealed class CheckItem
        {
            public int Rank;
            public string Title;
            public string Advice;
        }

        private static void AddCheck(List<CheckItem> items, int rank, string title, string advice)
        {
            items.Add(new CheckItem { Rank = rank, Title = title, Advice = advice });
        }

        private string BuildCheckReport(out bool hasProblem)
        {
            List<CheckItem> items = new List<CheckItem>();

            string scl = SclPreviewBox.Text;
            if (string.IsNullOrWhiteSpace(scl))
            {
                hasProblem = false;
                return "还没有代码。\n→ 怎么改:先点「生成 SCL 代码」,或在左边的预览框里手写一段 SCL。";
            }

            SclProgram program;
            try
            {
                program = SclProgram.Parse(scl);
            }
            catch (SclParseException ex)
            {
                hasProblem = true;
                return "上线检查:不通过 1 项\n\n" +
                       "[不通过] 第 " + ex.Line + " 行:语法读不懂 —— " + ex.Message + "\n" +
                       "    → 怎么改:看左边预览框第 " + ex.Line + " 行。" +
                       "常见原因有三种:VAR 区忘了写 END_VAR、语句末尾少分号、IF/END_IF 不配对。";
            }

            SclDeclarations decls = program.Declarations;

            if (string.IsNullOrWhiteSpace(decls.BlockName) || string.IsNullOrWhiteSpace(decls.BlockType))
            {
                AddCheck(items, 0, "第 1 行:没有找到块声明",
                    "第一行要写成 FUNCTION_BLOCK \"块名\" 或 FUNCTION \"块名\" : Void,块尾要有对应的 END_FUNCTION_BLOCK / END_FUNCTION。");
            }
            else
            {
                AddCheck(items, 3, "代码块:" + decls.BlockType + " \"" + decls.BlockName + "\"", null);
                string type = decls.BlockType.ToUpperInvariant();
                if (type == "DATA_BLOCK")
                {
                    if (!scl.Contains("STRUCT") || !scl.Contains("END_STRUCT"))
                    {
                        AddCheck(items, 1, "数据块里没有 STRUCT ... END_STRUCT",
                            "全局 DB 的变量要写在 STRUCT 里,每行写成 名称 : 类型;,例如 速度设定 : Int := 50;");
                    }
                    else
                    {
                        AddCheck(items, 3, "DB 的结构完整(有 STRUCT / END_STRUCT)", null);
                    }
                }
                else if (type == "ORGANIZATION_BLOCK")
                {
                    AddCheck(items, 2, "这是组织块(OB),由 PLC 按类型自动调度:" + ObTypeHint(decls.BlockName),
                        "OB1 用块名 Main,每个扫描周期执行一次;启动 OB100 用 Startup,只在上电时执行一次;" +
                        "OB30~38 是循环中断,块名可自取,但周期要在属性里设。");
                }
                else if (type == "FUNCTION")
                {
                    foreach (SclVarDecl v in decls.Vars)
                    {
                        if (v.IsTimerOrEdge)
                        {
                            AddCheck(items, 1, "FC 里声明了 " + v.TypeName + "(" + v.Name + "),FC 没有静态区,实例保不住状态",
                                "把定时/边沿改到 FB 的 VAR 静态区;FC 只保留纯计算/纯逻辑,或者干脆换成 FB。");
                        }
                    }
                }
            }

            string plcName = PlcBox.SelectedItem as string;
            if (_sessionHolder == null || string.IsNullOrEmpty(plcName))
            {
                AddCheck(items, 2, "还没有连接项目,无法检查块是否已写入项目",
                    "去「项目」页打开项目(或点「自动获取」),再在「高级选项」里选一个 PLC。");
            }
            else
            {
                try
                {
                    bool exists = Session.BlockExists(plcName, decls.BlockName);
                    if (exists)
                    {
                        AddCheck(items, 3, "项目里已经有这个块", null);
                    }
                    else
                    {
                        AddCheck(items, 1, "项目里还没有这个块",
                            "点上面的「写入 PLC 并编译」,编译通过后再点「上线检查」。");
                    }
                }
                catch (Exception ex)
                {
                    AddCheck(items, 2, "查块时出错:" + ex.Message,
                        "多半是博途连接断了:重新打开项目,或重启博途后再试。");
                }

                if (IsObOrDb(decls.BlockType))
                {
                    AddCheck(items, 3, "这是 " + (string.Equals(decls.BlockType, "DATA_BLOCK", StringComparison.OrdinalIgnoreCase)
                        ? "数据块 DB" : "组织块 OB") + ",不需要 OB1 调用", null);
                }
                else
                {
                    try
                    {
                        string ob = Session.FindMainOb(plcName, Log);
                        if (ob != null)
                        {
                            AddCheck(items, 3, "项目里有 OB1(\"" + ob + "\")", null);
                        }
                        else
                        {
                            AddCheck(items, 1, "项目里没有 OB1,程序不会被循环调用",
                                "点「OB1 调用」,程序会帮你新建 OB1(或者在现有 OB1 里加一行调用)。");
                        }
                    }
                    catch (Exception ex)
                    {
                        AddCheck(items, 2, "查 OB1 时出错:" + ex.Message, "检查博途是否还连得上,必要时重新打开项目。");
                    }
                }
            }

            if (IsObOrDb(decls.BlockType))
            {
                AddCheck(items, 3, "这段代码是 " + (string.Equals(decls.BlockType, "DATA_BLOCK", StringComparison.OrdinalIgnoreCase)
                    ? "数据块" : "组织块") + ",不需要 PLC 变量表", null);
            }
            else if (_tagTableCreated)
            {
                AddCheck(items, 3, "本次已经生成过 PLC 变量表", null);
            }
            else
            {
                AddCheck(items, 1, "还没有生成 PLC 变量表",
                    "点「生成变量表」,程序会按代码里的 VAR_INPUT / VAR_OUTPUT 建好 I/Q 地址。");
            }

            if (!IsObOrDb(decls.BlockType))
            {
                List<SclVarDecl> outputs = decls.InSection("Output");
                HashSet<string> assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                CollectAssignedNames(program.Body, assigned);

                if (outputs.Count == 0)
                {
                    AddCheck(items, 1, "这段代码没有 VAR_OUTPUT",
                        "在 VAR_OUTPUT ... END_VAR 里声明至少一个输出,例如 电机 : Bool; 否则外部看不到任何结果。");
                }
                else
                {
                    foreach (SclVarDecl output in outputs)
                    {
                        if (!assigned.Contains(output.Name))
                        {
                            AddCheck(items, 1, "输出 " + output.Name + " 在代码里没有被赋值,永远是 FALSE/0",
                                "在 BEGIN ... END 里给它赋值,例如 " + output.Name + " := 启动; 需要保持状态时用自锁写法。");
                        }
                    }

                    if (assigned.Count > 0)
                    {
                        AddCheck(items, 3, "输出变量已逐个检查(共 " + outputs.Count + " 个)", null);
                    }
                }
            }


            foreach (SclVarDecl declared in decls.Vars)
            {
                if (declared.IsTimerOrEdge &&
                    !string.Equals(declared.Section, "Static", StringComparison.OrdinalIgnoreCase))
                {
                    AddCheck(items, 1, declared.Name + "(" + declared.TypeName + ")声明在 " +
                                       SectionName(declared.Section) + ",定时器/边沿实例必须放在 VAR 区",
                        "把这一行从 " + SectionName(declared.Section) + " 区移到 VAR / VAR_STATIC 区(静态区),否则每次扫描都会重新生成实例。");
                }
            }

            if (_lastCompileOk)
            {
                AddCheck(items, 3, "最近一次写入后编译通过", null);
            }
            else
            {
                AddCheck(items, 1, "最近一次写入还没通过编译,或者还没写入",
                    "点「写入 PLC 并编译」;如果编译报错,看「日志」页里的错误行,改完再写入。");
            }

            AddCheck(items, 2, IsObOrDb(decls.BlockType)
                    ? "下载到真机、在线监控、强制变量"
                    : "下载到真机、在线监控、强制变量、确认 OB1 里真的调用了这个块",
                "这些 Openness 做不到,需要在博途里手动操作。");

            hasProblem = items.FindAll(i => i.Rank <= 1).Count > 0;
            return FormatCheck(items);
        }

        private static string FormatCheck(List<CheckItem> items)
        {
            items.Sort((a, b) => a.Rank.CompareTo(b.Rank));

            int fail = 0;
            int warn = 0;
            int manual = 0;
            int pass = 0;
            foreach (CheckItem item in items)
            {
                if (item.Rank == 0)
                {
                    fail++;
                }
                else if (item.Rank == 1)
                {
                    warn++;
                }
                else if (item.Rank == 2)
                {
                    manual++;
                }
                else
                {
                    pass++;
                }
            }

            StringBuilder builder = new StringBuilder();
            builder.AppendLine("上线检查:不通过 " + fail + " 项 · 要补 " + warn + " 项 · 需人工确认 " +
                               manual + " 项 · 通过 " + pass + " 项");
            builder.AppendLine("按顺序一条条改,每条下面都写着「怎么改」。");
            builder.AppendLine();

            foreach (CheckItem item in items)
            {
                string tag;
                if (item.Rank == 0)
                {
                    tag = "[不通过]";
                }
                else if (item.Rank == 1)
                {
                    tag = "[要补]";
                }
                else if (item.Rank == 2)
                {
                    tag = "[需人工确认]";
                }
                else
                {
                    tag = "[通过]";
                }

                builder.AppendLine(tag + " " + item.Title);
                if (item.Rank != 3 && !string.IsNullOrWhiteSpace(item.Advice))
                {
                    builder.AppendLine("    → 怎么改:" + item.Advice);
                }
            }

            return builder.ToString().TrimEnd();
        }

        private void ShowCheckList(string text)
        {
            CheckListBox.Text = text;
            CheckListBox.ScrollToHome();
            Log(text.Replace("\n", " | "));
        }

        /// <summary>把检查结果和当前代码发给 AI,只改检查里指出的问题,改完自动复查。</summary>
        private async void FixByAiButton_Click(object sender, RoutedEventArgs e)
        {
            string scl = SclPreviewBox.Text;
            if (string.IsNullOrWhiteSpace(scl))
            {
                MessageBox.Show(this, "还没有代码,先点「生成 SCL 代码」。", "没有代码",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return;
            }

            string report = _lastCheckReport;
            if (string.IsNullOrWhiteSpace(report))
            {
                report = BuildCheckReport(out bool ignored);
            }

            string originalButton = FixByAiButton.Content as string;
            FixByAiButton.IsEnabled = false;
            FixByAiButton.Content = "AI 正在改...";
            SetHint("正在把检查结果和代码发给 AI...");
            try
            {
                string reply = await Task.Run(() => LlmClient.FixSclByCheck(scl, report, config));
                string fixedCode = LlmClient.ExtractSclCode(reply);
                if (string.IsNullOrWhiteSpace(fixedCode))
                {
                    throw new InvalidOperationException("AI 的回复里没有可用的 SCL 代码块,原文:\n" + reply);
                }

                SclPreviewBox.Text = fixedCode;
                Log("AI 已按检查结果修改代码,现在自动重新检查。");
                CheckButton_Click(null, null);
                SetHint("AI 改完了,已自动重新检查。");
            }
            catch (Exception ex)
            {
                Log("AI 修复失败: " + ex.Message);
                MessageBox.Show(this, ex.Message, "AI 修复失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                FixByAiButton.Content = originalButton;
                FixByAiButton.IsEnabled = true;
            }
        }

        // -------------------------------------------------------- ⑤ 问 AI

        private void AiChatInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers == ModifierKeys.Shift)
            {
                return;
            }

            e.Handled = true;
            AiSendButton_Click(sender, e);
        }

        private async void AiSendButton_Click(object sender, RoutedEventArgs e)
        {
            string question = AiChatInput.Text.Trim();
            if (question.Length == 0)
            {
                return;
            }

            LlmConfig config = GetLlmConfig();
            if (config == null)
            {
                return;
            }

            string context = BuildAppContext();
            List<KeyValuePair<string, string>> history =
                new List<KeyValuePair<string, string>>(_aiChatHistory);

            AiChatInput.Clear();
            AppendAiChatMessage("user", question);
            AiSendButton.IsEnabled = false;
            AiSendButton.Content = "等...";
            try
            {
                string reply = await Task.Run(() => LlmClient.Chat(context, history, question, config));
                _aiLastReply = reply;
                AppendAiChatMessage("assistant", reply);
                AiApplyButton.IsEnabled = reply.IndexOf("```", StringComparison.Ordinal) >= 0;

                _aiChatHistory.Add(new KeyValuePair<string, string>("user", question));
                _aiChatHistory.Add(new KeyValuePair<string, string>("assistant", reply));
                while (_aiChatHistory.Count > 8)
                {
                    _aiChatHistory.RemoveAt(0);
                    _aiChatHistory.RemoveAt(0);
                }

                Log("AI 对话:" + question);
            }
            catch (Exception ex)
            {
                AppendAiChatMessage("assistant", "请求失败 —— " + ex.Message);
            }
            finally
            {
                AiSendButton.Content = "发送";
                AiSendButton.IsEnabled = true;
                AiChatInput.Focus();
            }
        }

        private void AiApplyButton_Click(object sender, RoutedEventArgs e)
        {
            string code = LlmClient.ExtractSclCode(_aiLastReply);
            if (string.IsNullOrWhiteSpace(code))
            {
                return;
            }

            MessageBoxResult confirm = MessageBox.Show(this,
                "用 AI 最近一次回答里的代码替换左边预览框?\n替换后可以点「写入 PLC 并编译」再点「上线检查」。",
                "替换预览框", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            SclPreviewBox.Text = code;
            SetHint("已换成 AI 给的代码,建议点一次「上线检查」。");
            Log("已把 AI 的代码换进预览框。");
        }

        private void AiClearButton_Click(object sender, RoutedEventArgs e)
        {
            _aiChatHistory.Clear();
            _aiLastReply = string.Empty;
            AiApplyButton.IsEnabled = false;
            ShowAiChatEmpty();
        }

        private void AppendAiChatMessage(string role, string text)
        {
            ChatView.AddMessage(AiChatPanel, AiChatScroll, role, text, DateTime.Now.ToString("HH:mm"),
                CopyChatText, null);
        }

        private void ShowAiChatEmpty()
        {
            ChatView.ShowEmpty(AiChatPanel, "还没有对话",
                "可以问:「上线检查为什么不通过?」「这个块怎么写才能编译过?」");
        }

        private void AiChatInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (AiChatInputHint != null)
            {
                AiChatInputHint.Visibility = AiChatInput.Text.Length == 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        /// <summary>
        /// 让 AI 看到这个工具的"全部现状":项目、PLC、功能描述、代码、检查结果、编译结果、最近日志。
        /// 只读界面里已有的文本,不去调 Openness(否则会卡界面)。
        /// </summary>
        private string BuildAppContext()
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("【工具】LogicVerse 逻域(WPF 桌面小工具),页面:项目 / 编写 / 入门 / 陪学 / 演练 / 日志。");
            builder.AppendLine("【项目状态】" + StatusText.Text);
            builder.AppendLine("【项目文件】" + (string.IsNullOrWhiteSpace(ProjectPathBox.Text)
                ? "(还没填)"
                : ProjectPathBox.Text.Trim()));

            string plcName = PlcBox.SelectedItem as string;
            builder.AppendLine("【当前 PLC】" + (string.IsNullOrEmpty(plcName) ? "(还没选)" : plcName));
            builder.AppendLine("【已生成变量表】" + (_tagTableCreated ? "是" : "否"));
            builder.AppendLine("【最近一次编译】" + (_lastCompileOk ? "通过" : "未通过或还没写入"));

            builder.AppendLine("【功能描述】" + (string.IsNullOrWhiteSpace(PromptBox.Text)
                ? "(空)"
                : PromptBox.Text.Trim()));
            builder.AppendLine("【编写页块类型】" + GetSelectedBlockKind());
            Lesson lesson = LessonList.SelectedItem as Lesson;
            builder.AppendLine("【入门页当前课】" + (lesson == null ? "(未知)" : lesson.Title + " " + lesson.BookRef));

            builder.AppendLine("【当前 SCL 代码】");
            builder.AppendLine("```scl");
            builder.AppendLine(string.IsNullOrWhiteSpace(SclPreviewBox.Text) ? "(空)" : SclPreviewBox.Text);
            builder.AppendLine("```");

            AppendLadderContext(builder);

            builder.AppendLine("【最近一次上线检查】");
            builder.AppendLine(string.IsNullOrWhiteSpace(_lastCheckReport)
                ? "(还没做过上线检查)"
                : _lastCheckReport);

            builder.AppendLine("【最近一次写入结果】" +
                               (string.IsNullOrWhiteSpace(ResultText.Text) ? "(还没有写入过)" : ResultText.Text.Trim()));

            builder.AppendLine("【最近日志】");
            string[] logLines = LogBox.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            int start = Math.Max(0, logLines.Length - 15);
            builder.AppendLine(start == 0
                ? string.Join(Environment.NewLine, logLines)
                : string.Join(Environment.NewLine, logLines, start, logLines.Length - start));

            return builder.ToString();
        }

        /// <summary>把梯形图页当前这张图带给全能 AI,用户可以直接问"讲讲这张图"。</summary>
        private void AppendLadderContext(StringBuilder builder)
        {
            builder.AppendLine("【梯形图页当前梯形图】");
            if (_ladder == null)
            {
                builder.AppendLine("(还没有生成梯形图)");
                return;
            }

            builder.AppendLine("生成时的控制要求:" +
                               (string.IsNullOrWhiteSpace(LadderRequestBox.Text)
                                   ? "(空)"
                                   : LadderRequestBox.Text.Trim()));
            builder.AppendLine("标题:" + _ladder.Title);
            if (!string.IsNullOrWhiteSpace(_ladder.Description))
            {
                builder.AppendLine("功能说明:" + _ladder.Description);
            }

            if (!string.IsNullOrWhiteSpace(_ladder.Explanation))
            {
                builder.AppendLine("模型给的讲解:" + _ladder.Explanation);
            }

            builder.AppendLine("变量表:");
            foreach (LadderTag tag in _ladder.Tags)
            {
                builder.AppendLine("- " + tag.Name + "(" + tag.Address + "," + tag.Type + ")" +
                                   (string.IsNullOrWhiteSpace(tag.Comment) ? string.Empty : " " + tag.Comment));
            }

            builder.AppendLine("梯级说明:");
            for (int i = 0; i < _ladder.Rungs.Count; i++)
            {
                LadderRung rung = _ladder.Rungs[i];
                builder.AppendLine((i + 1) + ". " +
                                   (string.IsNullOrWhiteSpace(rung.Comment) ? "(无注释)" : rung.Comment));
            }

            builder.AppendLine("等效 SCL:");
            builder.AppendLine("```scl");
            builder.AppendLine(_ladder.ToScl());
            builder.AppendLine("```");
        }

        /// <summary>「按建议修改」对话确认用:角色说明 + 原始需求 + 当前程序,只让模型确认改法。</summary>
        private static string BuildSclReviseContext(string previous, string originalRequest)
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("你是 LogicVerse 逻域(PLC 编程助手)里的\"修改确认助手\"。");
            builder.AppendLine("用户刚生成了一段程序,准备按建议做局部修改。你的任务是和用户确认:到底改哪一段、改成什么。");
            builder.AppendLine("规则:");
            builder.AppendLine("- 只做确认,不要输出完整代码,最多给几行关键片段示意;");
            builder.AppendLine("- 回答简短(2~5 句),中文,口语化;");
            builder.AppendLine("- 用户的要求有歧义(地址、延时时间、常开常闭、是否保留原逻辑)就直接问清楚,并给出你理解的默认方案;");
            builder.AppendLine("- 用户只说\"按建议改\"时,按他前面说的意思理解,不要反复确认。");
            builder.AppendLine();
            builder.AppendLine("【原始需求】");
            builder.AppendLine(string.IsNullOrWhiteSpace(originalRequest) ? "(空)" : originalRequest);
            builder.AppendLine();
            builder.AppendLine("【当前程序】");
            builder.AppendLine("```scl");
            builder.AppendLine(TrimForContext(previous, 6000));
            builder.AppendLine("```");
            return builder.ToString();
        }

        /// <summary>梯形图版的修改确认上下文,复用当前梯形图的文本快照,模型不用重新解析 JSON。</summary>
        private string BuildLadderReviseContext(string originalRequest)
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("你是 LogicVerse 逻域里的\"修改确认助手\"。");
            builder.AppendLine("用户刚生成了下面这张梯形图,准备按建议做局部修改。你的任务是和用户确认改哪一级、改成什么。");
            builder.AppendLine("规则:");
            builder.AppendLine("- 只做确认,不要输出整张梯形图,最多用一句话描述改动后的梯级逻辑;");
            builder.AppendLine("- 回答简短(2~5 句),中文,口语化;");
            builder.AppendLine("- 用户的要求有歧义(点位、延时、常开常闭)就直接问清楚,并给出你理解的默认方案。");
            builder.AppendLine();
            AppendLadderContext(builder);
            return TrimForContext(builder.ToString(), 7000);
        }

        /// <summary>上下文过长时截断,避免一次请求塞太多字符。</summary>
        private static string TrimForContext(string text, int max)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= max)
            {
                return text ?? string.Empty;
            }

            return text.Substring(0, max) + "\n...(已截断)";
        }

        private static void CollectAssignedNames(List<SclStmt> body, HashSet<string> names)
        {
            foreach (SclStmt stmt in body)
            {
                if (stmt is SclAssignStmt assign)
                {
                    names.Add(assign.Name);
                    continue;
                }

                if (stmt is SclIfStmt ifStmt)
                {
                    foreach (SclBranch branch in ifStmt.Branches)
                    {
                        CollectAssignedNames(branch.Body, names);
                    }
                    CollectAssignedNames(ifStmt.ElseBody, names);
                    continue;
                }

                if (stmt is SclCaseStmt caseStmt)
                {
                    foreach (SclCaseBranch branch in caseStmt.Branches)
                    {
                        CollectAssignedNames(branch.Body, names);
                    }
                    CollectAssignedNames(caseStmt.ElseBody, names);
                }
            }
        }

        private static string SectionName(string section)
        {
            switch (section)
            {
                case "Input": return "VAR_INPUT";
                case "Output": return "VAR_OUTPUT";
                case "InOut": return "VAR_IN_OUT";
                case "Temp": return "VAR_TEMP";
                case "Constant": return "VAR_CONSTANT";
                default: return "VAR";
            }
        }

        /// <summary>把变量名写成 SCL 里的全局符号形式:中文名必须用双引号包起来。</summary>
        private static string QuoteSymbol(string name)
        {
            return "\"" + (name ?? string.Empty).Replace("\"", string.Empty) + "\"";
        }

        private static PlcTagSpec BuildTagSpec(SclVarDecl decl, AddressAllocator allocator)
        {
            string dataType;
            string address;

            switch (decl.Kind)
            {
                case SclValueKind.Bool:
                    dataType = "Bool";
                    address = allocator.NextBool();
                    break;
                case SclValueKind.Int:
                    dataType = "Int";
                    address = allocator.NextWord();
                    break;
                case SclValueKind.Real:
                    dataType = "Real";
                    address = allocator.NextDWord();
                    break;
                case SclValueKind.Time:
                    dataType = "Time";
                    address = allocator.NextDWord();
                    break;
                default:
                    return null;
            }

            return new PlcTagSpec { Name = decl.Name, DataType = dataType, Address = address };
        }

        private static string BuildOb1Source(SclDeclarations decls)
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("ORGANIZATION_BLOCK \"Main\"");

            if (decls.IsFunctionBlock)
            {
                builder.AppendLine("VAR");
                builder.AppendLine("    实例1 : \"" + decls.BlockName + "\";");
                builder.AppendLine("END_VAR");
            }

            builder.AppendLine("BEGIN");

            if (decls.IsFunctionBlock)
            {
                builder.AppendLine("    " + BuildCallLine(decls, "实例1"));
                foreach (SclVarDecl output in decls.InSection("Output"))
                {
                    builder.AppendLine("    " + QuoteSymbol(output.Name) + " := 实例1." + QuoteSymbol(output.Name) + ";");
                }
            }
            else
            {
                builder.AppendLine("    " + BuildFunctionCallLine(decls));
            }

            builder.AppendLine("END_ORGANIZATION_BLOCK");
            return builder.ToString();
        }

        private static string BuildCallLine(SclDeclarations decls, string instanceName)
        {
            List<SclVarDecl> inputs = decls.InSection("Input");
            StringBuilder builder = new StringBuilder(instanceName + "(");
            for (int i = 0; i < inputs.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(", ");
                }
                builder.Append(QuoteSymbol(inputs[i].Name) + " := " + QuoteSymbol(inputs[i].Name));
            }
            builder.Append(");");
            return builder.ToString();
        }

        private static string BuildFunctionCallLine(SclDeclarations decls)
        {
            List<SclVarDecl> inputs = decls.InSection("Input");
            List<SclVarDecl> outputs = decls.InSection("Output");
            StringBuilder builder = new StringBuilder("\"" + decls.BlockName + "\"(");
            bool first = true;

            foreach (SclVarDecl input in inputs)
            {
                if (!first)
                {
                    builder.Append(", ");
                }
                builder.Append(QuoteSymbol(input.Name) + " := " + QuoteSymbol(input.Name));
                first = false;
            }

            foreach (SclVarDecl output in outputs)
            {
                if (!first)
                {
                    builder.Append(", ");
                }
                builder.Append(QuoteSymbol(output.Name) + " => " + QuoteSymbol(output.Name));
                first = false;
            }

            builder.Append(");");
            return builder.ToString();
        }

        private static string BuildManualOb1Text(SclDeclarations decls, string obName)
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("项目里已经有 OB1(\"" + obName + "\")。为避免覆盖你的程序,这里只给出调用代码:");
            builder.AppendLine();

            if (decls.IsFunctionBlock)
            {
                builder.AppendLine("1) 在 OB1 的静态区声明实例:实例1 : \"" + decls.BlockName + "\";");
                builder.AppendLine("2) 在 OB1 的程序里加:");
                builder.AppendLine("   " + BuildCallLine(decls, "实例1"));
                foreach (SclVarDecl output in decls.InSection("Output"))
                {
                    builder.AppendLine("   " + QuoteSymbol(output.Name) + " := 实例1." + QuoteSymbol(output.Name) + ";");
                }
            }
            else
            {
                builder.AppendLine("在 OB1 的程序里加:");
                builder.AppendLine("   " + BuildFunctionCallLine(decls));
            }

            builder.AppendLine();
            builder.AppendLine("提示:这些变量名要能在 PLC 变量表里找到,没有就先点「生成 PLC 变量表」。");
            return builder.ToString();
        }

        /// <summary>按起始地址(I0.0 / Q0.0)依次分配 Bool、Int、Real 的地址。</summary>
        private sealed class AddressAllocator
        {
            private readonly string _area;
            private int _byte;
            private int _bit;
            private readonly HashSet<int> _wordBytes = new HashSet<int>();

            /// <summary>已经被占用的位(byte.bit),自动分配位地址时跳过。</summary>
            private readonly HashSet<string> _usedBits = new HashSet<string>();

            /// <summary>已经有位被占用的字节;分配字地址时整字节跳过,避免 MW0 和 M0.3 撞车。</summary>
            private readonly HashSet<int> _bitBytes = new HashSet<int>();

            public AddressAllocator(string text, string defaultArea)
            {
                _area = defaultArea;
                string t = (text ?? string.Empty).Trim().TrimStart('%').ToUpperInvariant();

                if (t.Length > 0 && (t[0] == 'I' || t[0] == 'Q' || t[0] == 'M'))
                {
                    _area = t[0].ToString();
                    t = t.Substring(1);
                }

                if (t.Length > 0 && (t[0] == 'W' || t[0] == 'B' || t[0] == 'D'))
                {
                    t = t.Substring(1);
                }

                int dot = t.IndexOf('.');
                if (dot >= 0)
                {
                    int.TryParse(t.Substring(0, dot), out _byte);
                    int.TryParse(t.Substring(dot + 1), out _bit);
                }
                else
                {
                    int.TryParse(t, out _byte);
                    _bit = 0;
                }
            }

            private void SkipWordBytes()
            {
                while (_wordBytes.Contains(_byte))
                {
                    _byte++;
                }
            }

            /// <summary>登记一个已经写死的地址,自动分配时避开它。其他存储区的地址不影响本分配器。</summary>
            public void Reserve(string address)
            {
                string text = (address ?? string.Empty).Trim().TrimStart('%').ToUpperInvariant();
                if (text.Length == 0)
                {
                    return;
                }

                if (text[0] == 'I' || text[0] == 'Q' || text[0] == 'M')
                {
                    if (text[0].ToString() != _area)
                    {
                        return;
                    }

                    text = text.Substring(1);
                }

                int dot = text.IndexOf('.');
                if (dot >= 0)
                {
                    int byteIndex;
                    int bitIndex;
                    if (int.TryParse(text.Substring(0, dot), out byteIndex) &&
                        int.TryParse(text.Substring(dot + 1), out bitIndex))
                    {
                        _usedBits.Add(byteIndex + "." + bitIndex);
                        _bitBytes.Add(byteIndex);
                    }

                    return;
                }

                char kind = text.Length > 0 ? text[0] : '\0';
                if (kind == 'W' || kind == 'D' || kind == 'B')
                {
                    text = text.Substring(1);
                }

                int start;
                if (!int.TryParse(text, out start))
                {
                    return;
                }

                int size = kind == 'D' ? 4 : (kind == 'B' ? 1 : 2);
                for (int i = 0; i < size; i++)
                {
                    _wordBytes.Add(start + i);
                }
            }

            private void AdvanceBit()
            {
                _bit++;
                if (_bit >= 8)
                {
                    _bit = 0;
                    _byte++;
                }
            }

            public string NextBool()
            {
                while (true)
                {
                    SkipWordBytes();
                    string key = _byte + "." + _bit;
                    if (!_usedBits.Contains(key))
                    {
                        string address = _area + _byte + "." + _bit;
                        _usedBits.Add(key);
                        _bitBytes.Add(_byte);
                        AdvanceBit();
                        return address;
                    }

                    AdvanceBit();
                }
            }

            public string NextWord()
            {
                if (_byte % 2 != 0)
                {
                    _byte++;
                }

                while (_wordBytes.Contains(_byte) || _wordBytes.Contains(_byte + 1) ||
                       _bitBytes.Contains(_byte) || _bitBytes.Contains(_byte + 1))
                {
                    _byte += 2;
                }

                string address = _area + "W" + _byte;
                _wordBytes.Add(_byte);
                _wordBytes.Add(_byte + 1);
                _byte += 2;
                _bit = 0;
                return address;
            }

            public string NextDWord()
            {
                while (_byte % 4 != 0)
                {
                    _byte++;
                }

                while (_wordBytes.Contains(_byte) || _wordBytes.Contains(_byte + 1) ||
                       _wordBytes.Contains(_byte + 2) || _wordBytes.Contains(_byte + 3) ||
                       _bitBytes.Contains(_byte) || _bitBytes.Contains(_byte + 1) ||
                       _bitBytes.Contains(_byte + 2) || _bitBytes.Contains(_byte + 3))
                {
                    _byte += 4;
                }

                string address = _area + "D" + _byte;
                for (int i = 0; i < 4; i++)
                {
                    _wordBytes.Add(_byte + i);
                }
                _byte += 4;
                _bit = 0;
                return address;
            }
        }

        /// <summary>异常链里只要出现 "disposed"(博途被关闭后旧会话失效),就当作连接已断。</summary>
        private static bool IsDisposedError(Exception ex)
        {
            for (Exception current = ex; current != null; current = current.InnerException)
            {
                if (current.Message != null &&
                    current.Message.IndexOf("disposed", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>连接已坏:丢掉旧会话并清空 PLC 下拉,下一次打开/新建会自动重新建连。</summary>
        private void DropBrokenSession()
        {
            IDisposable disposable = _sessionHolder as IDisposable;
            if (disposable != null)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (Exception)
                {
                    // 会话已经失效,释放失败无所谓
                }
            }

            _sessionHolder = null;
            PlcBox.Items.Clear();
            PlcBox.IsEnabled = false;
            ListBlocksButton.IsEnabled = false;
            ExecuteButton.IsEnabled = false;
            TagTableButton.IsEnabled = false;
            Ob1Button.IsEnabled = false;
            OverviewCard.Visibility = Visibility.Collapsed;
            TagTableCard.Visibility = Visibility.Collapsed;
        }

        private void SetBusy(bool busy, string message)
        {
            BrowseButton.IsEnabled = !busy;
            // 打开项目时博途要启动好几秒,按钮不禁用的话连点两次会起两个实例去开同一个项目,
            // 第二个实例就报"存储区域为只读"。
            ConnectButton.IsEnabled = !busy && PublicApiLocator.IsAvailable;
            AutoDetectButton.IsEnabled = !busy && PublicApiLocator.IsAvailable;
            NewProjectButton.IsEnabled = !busy;
            ProjectPathBox.IsEnabled = !busy;
            if (!string.IsNullOrEmpty(message))
            {
                SetHint(message);
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            IDisposable disposable = _sessionHolder as IDisposable;
            if (disposable == null)
            {
                return;
            }

            try
            {
                disposable.Dispose();
            }
            catch (Exception ex)
            {
                Log("关闭会话时出错: " + ex.Message);
            }
        }
    }
}
