using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DW.Formats;

public enum PodSymbolKind { Function, Label, Literal, Variable, Parameter, Return, Constant }

/// <summary>Name table entry. Value: code word (Function, Label), cell or 0x8000 | frame slot (Variable, Parameter, Return), or the constant.</summary>
public readonly record struct PodSymbol(PodSymbolKind Kind, int Value, int Size, string Name)
{
    public bool IsLocal => Kind is PodSymbolKind.Variable or PodSymbolKind.Parameter or PodSymbolKind.Return && (Value & 0x8000) != 0;
}

/// <summary>Compiled script (*.pod): 146 ship brains (module MakeItSo) and 55 missions (module Control). Loader: ds9dw.exe 0x40feb0.</summary>
public sealed class Pod
{
    public string Module { get; private init; } = "";
    public int Entry { get; private init; }
    /// <summary>Initial values of the global memory; the literals follow the variables.</summary>
    public float[] Cells { get; private init; } = [];
    public ushort[] Code { get; private init; } = [];
    /// <summary>Source line of every code word.</summary>
    public ushort[] Lines { get; private init; } = [];
    /// <summary>In file order: the parameters and locals of a function follow its record.</summary>
    public PodSymbol[] Symbols { get; private init; } = [];

    /// <summary>Number of operand words per opcode; -1 = not an opcode.</summary>
    public static int Operands(int op) => op switch { >= 17 and <= 24 or 28 => 1, 26 or 27 or 32 => 2, 29 or 30 or 31 => 3, <= 25 => 0, _ => -1 };

    static readonly string[] Names =
    [
        "load", "store", "add", "sub", "mul", "div", "neg", "int", "round", "and", "or", "eq", "gt", "lt", "ge", "le", "ne",
        "addsp", "ret", "jmp", "call", "jz", "jnz", "lea", "push", "sys", "movi", "mov", "pushv", "forup", "fordown", "next", "case",
    ];

    public static Pod Parse(byte[] data)
    {
        int I32(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        ushort[] Words(int p, int n)
        {
            var r = new ushort[n];
            for (int i = 0; i < n; i++) r[i] = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p + i * 2));
            return r;
        }
        string Text(int p, int max) => Encoding.Latin1.GetString(data.AsSpan(p, max)).Split('\0')[0];

        if (data.Length < 0x24 || I32(0) != 0x444f50) throw new InvalidDataException("not a POD script");
        int words = I32(0x1c), cells = I32(0x20), q = 0x24 + cells * 4;
        var memory = new float[cells];
        Buffer.BlockCopy(data, 0x24, memory, 0, cells * 4);
        var code = Words(q, words);
        q += words * 2 + 4; // the source line count sits between code and line map
        var lines = Words(q, words);
        q += words * 2;
        var symbols = new PodSymbol[I32(q) + 1]; // the stored count is the last index
        q += 4;
        if (q + symbols.Length * 0x44 != data.Length) throw new InvalidDataException("POD size mismatch");
        for (int i = 0; i < symbols.Length; i++, q += 0x44)
            symbols[i] = new PodSymbol((PodSymbolKind)I32(q), I32(q + 4), I32(q + 8) & 0xffff, Text(q + 0x24, 32));
        return new Pod { Module = Text(4, 16), Entry = I32(0x18), Cells = memory, Code = code, Lines = lines, Symbols = symbols };
    }

    /// <summary>Every script of the archive under its lower-case file name with ".pod" (the engine compares case-insensitively).</summary>
    public static Dictionary<string, Pod> LoadAll(Bolt missions)
    {
        var all = new Dictionary<string, Pod>(StringComparer.OrdinalIgnoreCase);
        for (int g = 0; g < missions.Groups.Count; g++)
            for (int i = 0; i + 1 < missions.Groups[g].Length; i++)
                if (missions.Groups[g][i].Type == ResType.Pod && missions.Groups[g][i + 1].Type == ResType.PodName)
                    all[Encoding.Latin1.GetString(missions.Read(g, i + 1).AsSpan(8)).Split('\0')[0]] = Parse(missions.Read(g, i));
        return all;
    }

    public string FunctionAt(int pc) =>
        Symbols.Where(s => s.Kind == PodSymbolKind.Function && s.Value <= pc && pc < s.Value + Math.Max(1, s.Size)).Select(s => s.Name).FirstOrDefault("?");

    /// <summary>One line per instruction: "pc: op operands". Throws on an unknown opcode.</summary>
    public IEnumerable<string> Disassemble()
    {
        var functions = new Dictionary<int, string>();
        var locals = new Dictionary<int, Dictionary<int, string>>();
        var globals = new SortedList<int, PodSymbol>();
        int owner = -1;
        foreach (var s in Symbols)
        {
            if (s.Kind == PodSymbolKind.Function) { functions[s.Value] = s.Name; locals[owner = s.Value] = []; }
            else if (s.IsLocal && owner >= 0) locals[owner][s.Value & 0x7fff] = s.Name;
            else if (s.Kind == PodSymbolKind.Variable) globals[s.Value] = s;
        }
        Dictionary<int, string>? frame = null;

        string Address(int x)
        {
            if ((x & 0x8000) != 0) return frame != null && frame.TryGetValue(x & 0x7fff, out var n) ? n : $"L{x & 0x7fff}";
            foreach (var g in globals.Values)
                if (x >= g.Value && x < g.Value + Math.Max(1, g.Size)) return x == g.Value ? g.Name : $"{g.Name}+{x - g.Value}";
            return x < Cells.Length ? FormattableString.Invariant($"{Cells[x]:R}") : $"?{x}"; // literal
        }

        for (int pc = 0; pc < Code.Length;)
        {
            if (functions.TryGetValue(pc, out var fn)) { frame = locals[pc]; yield return $"{fn}:"; }
            int op = Code[pc], n = Operands(op);
            if (n < 0 || pc + n >= Code.Length) throw new InvalidDataException($"unknown opcode {op} at {pc}");
            var a = Code.AsSpan(pc + 1, n).ToArray();
            string text = op switch
            {
                17 or 24 => $"{(short)a[0]}",
                20 => functions.GetValueOrDefault(a[0], $"{a[0]}"),
                23 or 28 => Address(a[0]),
                26 => $"{Address(a[0])}, {(short)a[1]}",
                27 => $"{Address(a[0])}, {Address(a[1])}",
                29 or 30 or 31 => $"{Address(a[0])}, {Address(a[1])} -> {a[2]}",
                32 => $"{Address(a[0])} -> {a[1]}",
                _ => string.Join(' ', a),
            };
            yield return $"{pc,6}: {Names[op]} {text}".TrimEnd();
            pc += 1 + n;
        }
    }
}
