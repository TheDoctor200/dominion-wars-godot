using System;
using DW.Formats;

namespace DW.Sim.Script;

public enum VmResult
{
    /// <summary>Budget used up, or an intrinsic yielded; continue next tick.</summary>
    Ok = 1,
    // error codes of ds9dw.exe 0x493b10
    BadAddress = -3, DivideByZero = -4, BadOpcode = -5,
    /// <summary>The original does not check its 8192 cell stack or load/store addresses, it would corrupt memory here.</summary>
    Overrun = -7,
}

/// <summary>Running copy of a POD with its own memory. Survives between ticks.</summary>
public sealed class ScriptInstance
{
    public const int NotStarted = 0xffff; // main returns to this address, which starts it again

    public Pod Pod { get; }
    public float[] Cells { get; }
    internal readonly float[] Stack = new float[8192];
    internal int Pc, Sp, Bp;

    public int ProgramCounter => Pc;
    public bool Halted { get; internal set; } // instance flag 8

    public ScriptInstance(Pod pod)
    {
        Pod = pod;
        Cells = new float[pod.Cells.Length];
        Reset();
    }

    /// <summary>0x410400: initial memory, start at the entry point.</summary>
    public void Reset()
    {
        Pod.Cells.CopyTo(Cells, 0);
        Pc = NotStarted;
        Sp = -1;
        Bp = 0;
    }
}

/// <summary>Interpreter, ds9dw.exe 0x493b10. Every value is a float; addresses are cell numbers, 0x8000 | n on the stack.</summary>
public static class ScriptVm
{
    /// <param name="budget">Instructions to run. The value returned by <paramref name="syscall"/> is taken off as well.</param>
    /// <param name="syscall">Gets the intrinsic number, returns its cost; negative = stop for this tick (the intrinsic is not repeated).</param>
    public static VmResult Run(ScriptInstance vm, int budget, Func<int, int> syscall)
    {
        var code = vm.Pod.Code;
        var cells = vm.Cells;
        var st = vm.Stack;
        ref int pc = ref vm.Pc, sp = ref vm.Sp, bp = ref vm.Bp;

        while (budget != 0)
        {
            budget--;
            if (pc == ScriptInstance.NotStarted)
            {
                pc = vm.Pod.Entry;
                st[0] = ScriptInstance.NotStarted; // return address and frame of main
                st[1] = 0;
                sp = 1;
                bp = 0;
            }
            if ((uint)pc >= code.Length) return VmResult.BadAddress;
            // 8 cells cover the deepest access of a single instruction
            if (sp < 0 || sp > st.Length - 8 || bp < 0) return VmResult.Overrun;
            int op = code[pc++];
            switch (op)
            {
                case 0:
                {
                    int a = (int)st[sp];
                    var m = (a & 0x8000) != 0 ? st : cells;
                    if (m == st) a &= 0x7fff;
                    if ((uint)a >= m.Length) return VmResult.Overrun;
                    st[sp] = m[a];
                    break;
                }
                case 1:
                {
                    if (sp < 1) return VmResult.Overrun;
                    int a = (int)st[sp - 1];
                    var m = (a & 0x8000) != 0 ? st : cells;
                    if (m == st) a &= 0x7fff;
                    if ((uint)a >= m.Length) return VmResult.Overrun;
                    m[a] = st[sp];
                    sp -= 2;
                    break;
                }
                case >= 2 and <= 5 or >= 9 and <= 16:
                {
                    if (sp < 1) return VmResult.Overrun;
                    float b = st[sp--], a = st[sp];
                    float r = st[sp] = op switch
                    {
                        2 => a + b, 3 => a - b, 4 => a * b, 5 => a / b,
                        9 => Bool(!Zero(a) && !Zero(b)), 10 => Bool(!Zero(a) || !Zero(b)),
                        11 => Bool(Zero(a - b)), 12 => Bool(a > b), 13 => Bool(a < b), 14 => Bool(a >= b), 15 => Bool(a <= b),
                        _ => Bool(!Zero(a - b)),
                    };
                    // only +infinity (and 0/0) is an error, -1/0 goes on
                    if (op == 5 && !(r < float.PositiveInfinity)) return VmResult.DivideByZero;
                    break;
                }
                case 6: st[sp] = -st[sp]; break;
                case 7: st[sp] = (int)st[sp]; break;
                case 8: st[sp] = (int)(st[sp] + 0.5); break;
                case 17: sp += (short)code[pc++]; break;
                case 18:
                {
                    int n = code[pc];
                    if (bp + n + 1 >= st.Length) return VmResult.Overrun;
                    float value = st[sp];
                    pc = (int)st[bp + n];
                    int caller = (int)st[bp + n + 1];
                    sp = bp;
                    st[sp] = value;
                    bp = caller;
                    break;
                }
                case 19: pc = code[pc]; break;
                case 20:
                    st[++sp] = pc + 1;
                    st[++sp] = bp;
                    pc = code[pc];
                    bp = sp - code[pc + 1] - 1; // functions start with "push number of arguments"
                    break;
                case 21: pc = Zero(st[sp--]) ? code[pc] : pc + 1; break;
                case 22: pc = !Zero(st[sp--]) ? code[pc] : pc + 1; break;
                case 23:
                {
                    int a = code[pc++];
                    st[++sp] = (ushort)((a & 0x8000) != 0 ? a + bp : a);
                    break;
                }
                case 24: st[++sp] = (short)code[pc++]; break;
                case 25:
                {
                    int cost = syscall((int)st[sp--]);
                    budget = Math.Max(0, budget - cost);
                    if (cost < 0 && budget > 0) return VmResult.Ok;
                    break;
                }
                case 26: At(code[pc]) = (short)code[pc + 1]; pc += 2; break;
                case 27: At(code[pc]) = cells[code[pc + 1]]; pc += 2; break;
                case 28:
                {
                    int a = code[pc++];
                    if ((a & 0x8000) == 0 && a >= cells.Length) return VmResult.BadAddress;
                    st[++sp] = At(a);
                    break;
                }
                case 29: pc = At(code[pc]) > At(code[pc + 1]) ? code[pc + 2] : pc + 3; break;
                case 30: pc = At(code[pc]) < At(code[pc + 1]) ? code[pc + 2] : pc + 3; break;
                case 31: At(code[pc]) += At(code[pc + 1]); pc = code[pc + 2]; break;
                case 32: pc = (int)st[sp--] == (int)At(code[pc] | 0x8000) ? pc + 2 : code[pc + 1]; break;
                default: return VmResult.BadOpcode;
            }
        }
        return VmResult.Ok;

        ref float At(int address)
        {
            if ((address & 0x8000) != 0) return ref st[vm.Bp + (address & 0x7fff)];
            return ref cells[address];
        }
    }

    static float Bool(bool b) => b ? 1 : 0;
    // the x87 compares of the original treat "unordered" as equal
    static bool Zero(float x) => !(x < 0 || x > 0);
}
