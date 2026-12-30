using System;
using System.Collections.Generic;

// Crispy tileset animations: runs small Thumb routines of the ROM in a sandbox, to see which tiles a tileset animation copies and when.
// Nothing is written to the ROM: RAM is a scratch copy that lives here.
namespace HavenSoft.HexManiac.Core.Models.TilesetStudio {
   public class ThumbRunner {
      private const uint ReturnAddress = 0xFFFFFFFE, StackTop = 0x03007F00;
      private readonly Func<int, byte> rom;
      private readonly int romLength;
      private readonly byte[] ewram = new byte[0x40000], iwram = new byte[0x8000];
      private readonly uint[] r = new uint[16];
      private bool n, z, c, v;

      /// <summary> Called when the code reaches one of these addresses: the routine is skipped and the code goes on after the call. </summary>
      public Dictionary<int, Action<uint, uint, uint>> Hooks { get; } = new();
      /// <summary> Writes outside the stack since the last Call. </summary>
      public HashSet<uint> Writes { get; } = new();
      public int MaxSteps { get; set; } = 20000;

      public ThumbRunner(Func<int, byte> rom, int romLength) => (this.rom, this.romLength) = (rom, romLength);

      public class UnsupportedException : Exception { public UnsupportedException(string message) : base(message) { } }

      private byte[] Region(uint address, out int offset) {
         offset = 0;
         switch (address >> 24) {
            case 2: offset = (int)(address & 0x3FFFF); return ewram;
            case 3: offset = (int)(address & 0x7FFF); return iwram;
            default: return null;
         }
      }
      private byte Read8(uint address) {
         if (address >= 0x08000000 && address - 0x08000000 < romLength) return rom((int)(address - 0x08000000));
         var mem = Region(address, out var o);
         if (mem == null) throw new UnsupportedException($"legge da {address:X8}");
         return mem[o];
      }
      public uint Read(uint address, int size) {
         uint value = 0;
         for (int i = 0; i < size; i++) value |= (uint)Read8(address + (uint)i) << (8 * i);
         return value;
      }
      public void Write(uint address, uint value, int size) {
         var mem = Region(address, out _);
         if (mem == null) { Writes.Add(address); return; }   // video memory, registers: noted, not simulated
         for (int i = 0; i < size; i++) { Region(address + (uint)i, out var o); mem[o] = (byte)(value >> (8 * i)); }
         if (!(address >= StackTop - 0x400 && address < StackTop)) Writes.Add(address);
      }

      private uint Add(uint a, uint b, bool carry, bool flags) {
         ulong wide = (ulong)a + b + (carry ? 1u : 0u);
         var res = (uint)wide;
         if (flags) { NZ(res); c = wide > 0xFFFFFFFF; v = (~(a ^ b) & (a ^ res) & 0x80000000) != 0; }
         return res;
      }
      private uint Sub(uint a, uint b, bool flags) => Add(a, ~b, true, flags);
      private void NZ(uint value) { n = (value & 0x80000000) != 0; z = value == 0; }
      private uint Shift(int kind, uint value, int amount) {   // 0 LSL, 1 LSR, 2 ASR
         if (amount == 0) return value;
         switch (kind) {
            case 0: c = amount <= 32 && ((value >> (32 - amount)) & 1) != 0; return amount >= 32 ? 0 : value << amount;
            case 1: c = amount <= 32 && ((value >> (amount - 1)) & 1) != 0; return amount >= 32 ? 0 : value >> amount;
            default: if (amount >= 32) amount = 32; c = (((int)value >> Math.Min(31, amount - 1)) & 1) != 0; return (uint)((int)value >> Math.Min(31, amount));
         }
      }

      /// <summary> Runs a Thumb routine until it returns. </summary>
      public uint Call(int address, uint r0 = 0) {
         Writes.Clear();
         Array.Clear(r, 0, 16);
         r[0] = r0; r[13] = StackTop; r[14] = ReturnAddress;
         var pc = 0x08000000u + (uint)(address & ~1);
         for (int step = 0; step < MaxSteps; step++) {
            if ((pc & ~1u) == (ReturnAddress & ~1u)) return r[0];
            pc &= ~1u;
            if (pc < 0x08000000 || pc - 0x08000000 >= romLength - 1) throw new UnsupportedException($"salta a {pc:X8}");
            if (Hooks.TryGetValue((int)(pc - 0x08000000), out var hook)) { hook(r[0], r[1], r[2]); pc = r[14]; continue; }
            pc = Step(pc);
         }
         throw new UnsupportedException("non finisce");
      }

      private uint Step(uint pc) {
         var op = (int)Read(pc, 2);
         var next = pc + 2;
         int rd = op & 7, rs = (op >> 3) & 7, rn = (op >> 6) & 7, r8 = (op >> 8) & 7, imm8 = op & 0xFF, imm5 = (op >> 6) & 31;
         switch (op >> 11) {
            case 0: r[rd] = Shift(0, r[rs], imm5); NZ(r[rd]); return next;
            case 1: r[rd] = Shift(1, r[rs], imm5 == 0 ? 32 : imm5); NZ(r[rd]); return next;
            case 2: r[rd] = Shift(2, r[rs], imm5 == 0 ? 32 : imm5); NZ(r[rd]); return next;
            case 3: {
               var b = (op & 0x400) != 0 ? (uint)rn : r[rn];
               r[rd] = (op & 0x200) != 0 ? Sub(r[rs], b, true) : Add(r[rs], b, false, true);
               return next;
            }
            case 4: r[r8] = (uint)imm8; NZ(r[r8]); return next;
            case 5: Sub(r[r8], (uint)imm8, true); return next;
            case 6: r[r8] = Add(r[r8], (uint)imm8, false, true); return next;
            case 7: r[r8] = Sub(r[r8], (uint)imm8, true); return next;
            case 8: return (op & 0x400) != 0 ? High(op, pc, next) : Alu((op >> 6) & 15, rd, rs, next);
            case 9: r[r8] = Read(((pc + 4) & ~3u) + (uint)imm8 * 4, 4); return next;
            case 10: case 11: {
               var a = r[rs] + r[rn];
               switch ((op >> 9) & 7) {
                  case 0: Write(a & ~3u, r[rd], 4); break;
                  case 1: Write(a & ~1u, r[rd], 2); break;
                  case 2: Write(a, r[rd], 1); break;
                  case 3: r[rd] = (uint)(sbyte)Read(a, 1); break;
                  case 4: r[rd] = Read(a & ~3u, 4); break;
                  case 5: r[rd] = Read(a & ~1u, 2); break;
                  case 6: r[rd] = Read(a, 1); break;
                  default: r[rd] = (uint)(short)Read(a & ~1u, 2); break;
               }
               return next;
            }
            case 12: Write((r[rs] + (uint)imm5 * 4) & ~3u, r[rd], 4); return next;
            case 13: r[rd] = Read((r[rs] + (uint)imm5 * 4) & ~3u, 4); return next;
            case 14: Write(r[rs] + (uint)imm5, r[rd], 1); return next;
            case 15: r[rd] = Read(r[rs] + (uint)imm5, 1); return next;
            case 16: Write((r[rs] + (uint)imm5 * 2) & ~1u, r[rd], 2); return next;
            case 17: r[rd] = Read((r[rs] + (uint)imm5 * 2) & ~1u, 2); return next;
            case 18: Write(r[13] + (uint)imm8 * 4, r[r8], 4); return next;
            case 19: r[r8] = Read(r[13] + (uint)imm8 * 4, 4); return next;
            case 20: r[r8] = ((pc + 4) & ~3u) + (uint)imm8 * 4; return next;
            case 21: r[r8] = r[13] + (uint)imm8 * 4; return next;
            case 22: case 23: {
               if ((op & 0xFF00) == 0xB000) { r[13] = (op & 0x80) != 0 ? r[13] - (uint)(op & 0x7F) * 4 : r[13] + (uint)(op & 0x7F) * 4; return next; }
               if ((op & 0xFE00) == 0xB400) {
                  if ((op & 0x100) != 0) { r[13] -= 4; Write(r[13], r[14], 4); }
                  for (int i = 7; i >= 0; i--) if ((op & (1 << i)) != 0) { r[13] -= 4; Write(r[13], r[i], 4); }
                  return next;
               }
               if ((op & 0xFE00) == 0xBC00) {
                  for (int i = 0; i < 8; i++) if ((op & (1 << i)) != 0) { r[i] = Read(r[13], 4); r[13] += 4; }
                  if ((op & 0x100) != 0) { next = Read(r[13], 4); r[13] += 4; }
                  return next;
               }
               break;
            }
            case 24: {
               var a = r[r8];
               for (int i = 0; i < 8; i++) if ((op & (1 << i)) != 0) { Write(a, r[i], 4); a += 4; }
               r[r8] = a; return next;
            }
            case 25: {
               var a = r[r8];
               for (int i = 0; i < 8; i++) if ((op & (1 << i)) != 0) { r[i] = Read(a, 4); a += 4; }
               if ((op & (1 << r8)) == 0) r[r8] = a;
               return next;
            }
            case 26: case 27: {
               var cond = (op >> 8) & 15;
               if (cond == 15) { Swi(op & 0xFF); return next; }
               if (cond == 14) break;
               var ok = cond switch {
                  0 => z, 1 => !z, 2 => c, 3 => !c, 4 => n, 5 => !n, 6 => v, 7 => !v,
                  8 => c && !z, 9 => !c || z, 10 => n == v, 11 => n != v, 12 => !z && n == v, _ => z || n != v,
               };
               return ok ? (uint)(pc + 4 + (sbyte)imm8 * 2) : next;
            }
            case 28: return (uint)(pc + 4 + ((op & 0x7FF) << 21 >> 20));
            case 30: {
               var op2 = (int)Read(pc + 2, 2);
               if (op2 >> 11 != 31) break;
               var offset = ((op & 0x7FF) << 21 >> 9) + ((op2 & 0x7FF) << 1);
               r[14] = (pc + 4) | 1;
               return (uint)(pc + 4 + offset);
            }
         }
         throw new UnsupportedException($"istruzione {op:X4} a {pc:X8}");
      }

      private uint High(int op, uint pc, uint next) {
         int rd = (op & 7) | ((op >> 4) & 8), rs = (op >> 3) & 15;
         uint Get(int i) => i == 15 ? pc + 4 : r[i];
         switch ((op >> 8) & 3) {
            case 0: { var x = Get(rd) + Get(rs); if (rd == 15) return x; r[rd] = x; return next; }
            case 1: Sub(Get(rd), Get(rs), true); return next;
            case 2: if (rd == 15) return Get(rs); r[rd] = Get(rs); return next;
            default: {
               var target = Get(rs);
               if ((target & 1) == 0 && target != ReturnAddress) throw new UnsupportedException("passa al codice ARM");
               return target;
            }
         }
      }

      private uint Alu(int kind, int rd, int rs, uint next) {
         uint a = r[rd], b = r[rs];
         switch (kind) {
            case 0: r[rd] = a & b; break;
            case 1: r[rd] = a ^ b; break;
            case 2: r[rd] = Shift(0, a, (int)(b & 0xFF)); break;
            case 3: r[rd] = Shift(1, a, (int)(b & 0xFF)); break;
            case 4: r[rd] = Shift(2, a, (int)(b & 0xFF)); break;
            case 5: r[rd] = Add(a, b, c, true); return next;
            case 6: r[rd] = Add(a, ~b, c, true); return next;
            case 7: { var s = (int)(b & 31); r[rd] = s == 0 ? a : (a >> s) | (a << (32 - s)); if ((b & 0xFF) != 0) c = (r[rd] & 0x80000000) != 0; break; }
            case 8: NZ(a & b); return next;
            case 9: r[rd] = Sub(0, b, true); return next;
            case 10: Sub(a, b, true); return next;
            case 11: Add(a, b, false, true); return next;
            case 12: r[rd] = a | b; break;
            case 13: r[rd] = a * b; break;
            case 14: r[rd] = a & ~b; break;
            default: r[rd] = ~b; break;
         }
         NZ(r[rd]);
         return next;
      }

      private void Swi(int id) {
         switch (id) {
            case 6: {   // Div
               int a = (int)r[0], b = (int)r[1];
               if (b == 0) throw new UnsupportedException("divisione per zero");
               r[0] = (uint)(a / b); r[1] = (uint)(a % b); r[3] = (uint)Math.Abs(a / b);
               return;
            }
            case 11: case 12: Writes.Add(r[1]); return;   // CpuSet, CpuFastSet: noted, not simulated
            default: throw new UnsupportedException($"chiamata al BIOS {id}");
         }
      }
   }
}
