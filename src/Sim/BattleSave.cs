using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DW.Formats;
using DW.Sim.Script;

namespace DW.Sim;

/// <summary>
/// A running battle as bytes: every object reachable from <see cref="Battle"/> with all its fields, so new fields are saved without
/// further work. Game data is stored as an index. The format is ours, the original's .sav is a memory dump (0x450e30).
/// A file can only name types that the fields of Battle can hold. Delegates are not stored, <see cref="Battle.Bind"/> sets them again.
/// Layout: magic, fingerprint of types and game data, SHA-256 of the rest, compressed: type of every object, then their contents.
/// shortcut: any change to the fields of the simulation makes older battles unreadable, store field names when saves have to survive updates
/// </summary>
public static class BattleSave
{
    const uint Magic = 0x53425744; // DWBS
    const int Head = 4 + 32 + 32, MaxSize = 1 << 28;
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    // ---------------------------------------------------------------- types

    static readonly Dictionary<Type, FieldInfo[]> Fields = [];       // all visited types
    static readonly Type[] Types = FindTypes();                      // classes, arrays and collections; the file holds indices into it
    static readonly Dictionary<Type, int> TypeIndex = Types.Select((t, i) => (t, i)).ToDictionary(p => p.t, p => p.i);

    static bool IsPlain(Type t) => t.IsPrimitive || t.IsEnum;
    static bool IsCollection(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() is var g && (g == typeof(List<>) || g == typeof(Queue<>) || g == typeof(Dictionary<,>));

    static Type[] FindTypes()
    {
        var all = typeof(Battle).Assembly.GetTypes();
        Visit(typeof(Battle));
        return [.. Fields.Keys.Where(t => !t.IsValueType && !t.IsAbstract).OrderBy(t => t.ToString(), StringComparer.Ordinal)];

        void Visit(Type t)
        {
            if (Nullable.GetUnderlyingType(t) is { } inner) { Visit(inner); return; }
            // game data is only referred to; what else is left out here makes Save fail when a field really holds it
            if (IsPlain(t) || t == typeof(string) || t == typeof(ShipData) || t == typeof(Pod) || t.IsInterface || typeof(Delegate).IsAssignableFrom(t) || Fields.ContainsKey(t)) return;
            if (t.IsArray) { Fields[t] = []; Visit(t.GetElementType()!); return; }
            if (IsCollection(t)) { Fields[t] = []; foreach (var a in t.GetGenericArguments()) Visit(a); return; }
            if (!t.IsValueType && t.Assembly != typeof(Battle).Assembly) return;
            var list = new List<FieldInfo>();
            for (var c = t; c != null && c != typeof(object) && c != typeof(ValueType); c = c.BaseType) list.AddRange(c.GetFields(Instance).OrderBy(f => f.Name, StringComparer.Ordinal));
            Fields[t] = [.. list];
            foreach (var f in list) Visit(f.FieldType);
            if (!t.IsSealed) foreach (var s in all) if (s.IsSubclassOf(t)) Visit(s);
        }
    }

    // ---------------------------------------------------------------- game data

    /// <summary>Everything a battle may refer to in the player's installation, in a fixed order.</summary>
    static List<object> GameObjects(ShipData data, IReadOnlyDictionary<string, Pod> pods) =>
        [data, pods, .. data.Components, .. data.Classes, .. data.Classes.SelectMany(c => c.Mounts), .. data.Captains, .. pods.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value)];

    static byte[] Fingerprint(ShipData data, IReadOnlyDictionary<string, Pod> pods)
    {
        var s = new StringBuilder();
        foreach (var (t, fields) in Fields.OrderBy(p => p.Key.ToString(), StringComparer.Ordinal))
            s.Append(t).Append(':').AppendJoin(',', fields.Select(f => f.Name + " " + f.FieldType)).Append('\n');
        s.AppendJoin(',', data.Components.Select(c => (int)c.Type)).AppendJoin(',', data.Classes.Select(c => c.Name + c.Mounts.Count)).AppendJoin(',', data.Captains.Select(c => c.Name));
        foreach (var (name, pod) in pods.OrderBy(p => p.Key, StringComparer.Ordinal)) s.Append(name).Append(pod.Code.Length).Append('/').Append(pod.Cells.Length);
        return SHA256.HashData(Encoding.UTF8.GetBytes(s.ToString()));
    }

    // ---------------------------------------------------------------- writing

    public static byte[] Save(Battle battle, ShipData data, IReadOnlyDictionary<string, Pod> pods)
    {
        var known = new Dictionary<object, int>(ReferenceEqualityComparer.Instance); // > 0 object of the file, < 0 game data
        var game = GameObjects(data, pods);
        for (int i = 0; i < game.Count; i++) known.TryAdd(game[i], -1 - i);
        var objects = new List<object> { battle };
        known[battle] = 1;
        using var body = new MemoryStream();
        using var w = new BinaryWriter(body);

        for (int i = 0; i < objects.Count; i++) Content(objects[i]);         // grows while it runs: no recursion, however long the chains

        using var packed = new MemoryStream();
        using (var z = new BinaryWriter(new DeflateStream(packed, CompressionLevel.Fastest)))
        {
            z.Write(objects.Count);
            foreach (var o in objects)
            {
                z.Write((ushort)TypeIndex[o.GetType()]);
                if (o is Array a) for (int d = 0; d < a.Rank; d++) z.Write(a.GetLength(d));
            }
            z.Write(body.GetBuffer(), 0, (int)body.Length);
        }
        var rest = packed.ToArray();
        return [.. BitConverter.GetBytes(Magic), .. Fingerprint(data, pods), .. SHA256.HashData(rest), .. rest];

        void Ref(object? o)
        {
            int id = 0;
            if (o != null && !known.TryGetValue(o, out id))
            {
                if (!TypeIndex.ContainsKey(o.GetType())) throw new NotSupportedException($"BattleSave: {o.GetType()} is not a type of the simulation");
                objects.Add(o);
                known[o] = id = objects.Count;
            }
            w.Write(id);
        }

        void Content(object o)
        {
            var t = o.GetType();
            if (o is Array a)
            {
                var e = t.GetElementType()!;
                if (IsPlain(e)) w.Write(Bytes(a, e)); else foreach (var v in a) Value(e, v);
            }
            else if (o is IDictionary d)
            {
                w.Write(d.Count);
                foreach (DictionaryEntry p in d) { Value(t.GenericTypeArguments[0], p.Key); Value(t.GenericTypeArguments[1], p.Value); }
            }
            else if (o is ICollection c)
            {
                w.Write(c.Count);
                foreach (var v in c) Value(t.GenericTypeArguments[0], v);
            }
            else foreach (var f in Fields[t]) Value(f.FieldType, f.GetValue(o));
        }

        void Value(Type t, object? v)
        {
            if (Nullable.GetUnderlyingType(t) is { } inner) { w.Write(v != null); if (v != null) Value(inner, v); }
            else if (t == typeof(string)) { w.Write(v != null); if (v != null) w.Write((string)v); }
            else if (typeof(Delegate).IsAssignableFrom(t)) w.Write(v != null);
            else if (!t.IsValueType) Ref(v);
            else if (!IsPlain(t)) foreach (var f in Fields[t]) Value(f.FieldType, f.GetValue(v));
            else switch (Type.GetTypeCode(t))
            {
                case TypeCode.Boolean: w.Write((bool)v!); break;
                case TypeCode.Byte: w.Write((byte)v!); break;
                case TypeCode.Int16: w.Write((short)v!); break;
                case TypeCode.UInt16: w.Write((ushort)v!); break;
                case TypeCode.Int32: w.Write((int)v!); break;
                case TypeCode.UInt32: w.Write((uint)v!); break;
                case TypeCode.Int64: w.Write((long)v!); break;
                case TypeCode.UInt64: w.Write((ulong)v!); break;
                case TypeCode.Single: w.Write((float)v!); break;
                case TypeCode.Double: w.Write((double)v!); break;
                default: throw new NotSupportedException($"BattleSave: {t}");
            }
        }
    }

    static Span<byte> Bytes(Array a, Type element) => MemoryMarshal.CreateSpan(ref MemoryMarshal.GetArrayDataReference(a),
        a.Length * Marshal.SizeOf(element == typeof(bool) ? typeof(byte) : element.IsEnum ? element.GetEnumUnderlyingType() : element));

    // ---------------------------------------------------------------- reading

    /// <exception cref="InvalidDataException">damaged, of another version of the port, or made with other game data</exception>
    public static Battle Load(byte[] file, ShipData data, IReadOnlyDictionary<string, Pod> pods)
    {
        if (file.Length < Head || BitConverter.ToUInt32(file) != Magic) throw new InvalidDataException("not a saved battle");
        if (!file.AsSpan(4, 32).SequenceEqual(Fingerprint(data, pods))) throw new InvalidDataException("battle of another version");
        if (!file.AsSpan(36, 32).SequenceEqual(SHA256.HashData(file.AsSpan(Head)))) throw new InvalidDataException("damaged battle");
        try
        {
            using var z = new DeflateStream(new MemoryStream(file, Head, file.Length - Head), CompressionMode.Decompress);
            using var all = new MemoryStream();
            var part = new byte[65536];
            for (int n; (n = z.Read(part)) > 0; all.Write(part, 0, n)) if (all.Length > MaxSize) throw new InvalidDataException("too large");
            // a file can be whole and still hold nonsense: a copy has to survive a tick before anybody uses it
            Read(all, data, pods).Tick();
            return Read(all, data, pods);
        }
        catch (Exception e) when (e is not (InvalidDataException or OutOfMemoryException)) { throw new InvalidDataException("damaged battle", e); }
    }

    static Battle Read(MemoryStream from, ShipData data, IReadOnlyDictionary<string, Pod> pods)
    {
        from.Position = 0;
        using var r = new BinaryReader(from, Encoding.UTF8, true);
        var game = GameObjects(data, pods);
        var objects = new object[Count()];
        long cells = 0;
        for (int i = 0; i < objects.Length; i++)
        {
            var t = Types[r.ReadUInt16()];
            if (!t.IsArray) { objects[i] = IsCollection(t) ? Activator.CreateInstance(t)! : RuntimeHelpers.GetUninitializedObject(t); continue; }
            var size = new int[t.GetArrayRank()];
            long n = 1;
            for (int d = 0; d < size.Length; d++) n = checked(n * (size[d] = Count()));
            // every element takes at least a byte of the file, so the file limits the memory
            if ((cells += n) > from.Length) throw new InvalidDataException("bad size");
            objects[i] = Array.CreateInstance(t.GetElementType()!, size);
        }
        foreach (var o in objects) Content(o);
        if (from.Position != from.Length) throw new InvalidDataException("bad size");
        var battle = (Battle)objects[0];
        battle.Bind();
        return battle;

        int Count() => r.ReadInt32() is var n && n >= 0 && n <= from.Length - from.Position ? n : throw new InvalidDataException("bad size");

        void Content(object o)
        {
            var t = o.GetType();
            if (o is Array a)
            {
                var e = t.GetElementType()!;
                if (IsPlain(e)) { r.BaseStream.ReadExactly(Bytes(a, e)); return; }
                for (int i = 0; i < a.Length; i++) a.SetValue(Value(e), i);
            }
            else if (o is IDictionary d)
                for (int n = Count(); n > 0; n--) d.Add(Value(t.GenericTypeArguments[0])!, Value(t.GenericTypeArguments[1]));
            else if (o is IList l)
                for (int n = Count(); n > 0; n--) l.Add(Value(t.GenericTypeArguments[0]));
            else if (IsCollection(t))
            {
                var enqueue = t.GetMethod("Enqueue")!;
                for (int n = Count(); n > 0; n--) enqueue.Invoke(o, [Value(t.GenericTypeArguments[0])]);
            }
            else foreach (var f in Fields[t]) f.SetValue(o, Value(f.FieldType));
        }

        object? Value(Type t)
        {
            if (Nullable.GetUnderlyingType(t) is { } inner) return r.ReadBoolean() ? Value(inner) : null;
            if (t == typeof(string)) return r.ReadBoolean() ? r.ReadString() : null;
            if (typeof(Delegate).IsAssignableFrom(t)) { r.ReadBoolean(); return null; }
            if (!t.IsValueType)
            {
                int id = r.ReadInt32();
                return id == 0 ? null : id > 0 ? objects[id - 1] : game[-1 - id];     // the wrong type fails when it is assigned
            }
            if (!IsPlain(t))
            {
                object s = RuntimeHelpers.GetUninitializedObject(t);
                foreach (var f in Fields[t]) f.SetValue(s, Value(f.FieldType));
                return s;
            }
            object v = Type.GetTypeCode(t) switch
            {
                TypeCode.Boolean => r.ReadBoolean(), TypeCode.Byte => r.ReadByte(), TypeCode.Int16 => r.ReadInt16(), TypeCode.UInt16 => r.ReadUInt16(),
                TypeCode.Int32 => r.ReadInt32(), TypeCode.UInt32 => r.ReadUInt32(), TypeCode.Int64 => r.ReadInt64(), TypeCode.UInt64 => r.ReadUInt64(),
                TypeCode.Single => r.ReadSingle(), TypeCode.Double => r.ReadDouble(), _ => throw new NotSupportedException($"BattleSave: {t}"),
            };
            return t.IsEnum ? Enum.ToObject(t, v) : v;
        }
    }
}
