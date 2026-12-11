// IL stub: exports DS_Entry from a native-looking x64 DLL and forwards to HpTwain.Ds.Entry in HpScan3770.Core.dll (next to this file).
.assembly extern mscorlib { .publickeytoken = (B7 7A 5C 56 19 34 E0 89) .ver 4:0:0:0 }
.assembly HpScan3770 { }
.module HpScan3770.ds
.corflags 0x00000000
.vtfixup [1] int64 fromunmanaged at VT_01
.data VT_01 = int64(0)

.class public auto ansi abstract sealed beforefieldinit HpScan3770.Stub extends [mscorlib]System.Object
{
  .field private static class [mscorlib]System.Reflection.MethodInfo m

  .method public static uint16 DS_Entry(native int origin, uint32 dg, uint16 dat, uint16 msg, native int data) cil managed
  {
    .vtentry 1 : 1
    .export [1] as DS_Entry
    .maxstack 8
    .locals init (class [mscorlib]System.Reflection.MethodInfo mi, class [mscorlib]System.Reflection.Assembly asm, string dir, object[] args, uint16 res)
    .try
    {
      ldsfld class [mscorlib]System.Reflection.MethodInfo HpScan3770.Stub::m
      brtrue.s HAVE
      call class [mscorlib]System.Reflection.Assembly [mscorlib]System.Reflection.Assembly::GetExecutingAssembly()
      callvirt instance string [mscorlib]System.Reflection.Assembly::get_Location()
      call string [mscorlib]System.IO.Path::GetDirectoryName(string)
      ldstr "HpScan3770.Core.dll"
      call string [mscorlib]System.IO.Path::Combine(string, string)
      call class [mscorlib]System.Reflection.Assembly [mscorlib]System.Reflection.Assembly::LoadFrom(string)
      ldstr "HpTwain.Ds"
      callvirt instance class [mscorlib]System.Type [mscorlib]System.Reflection.Assembly::GetType(string)
      ldstr "Entry"
      callvirt instance class [mscorlib]System.Reflection.MethodInfo [mscorlib]System.Type::GetMethod(string)
      stsfld class [mscorlib]System.Reflection.MethodInfo HpScan3770.Stub::m
HAVE: ldc.i4.5
      newarr [mscorlib]System.Object
      stloc.3
      ldloc.3
      ldc.i4.0
      ldarg.0
      box native int
      stelem.ref
      ldloc.3
      ldc.i4.1
      ldarg.1
      box [mscorlib]System.UInt32
      stelem.ref
      ldloc.3
      ldc.i4.2
      ldarg.2
      box [mscorlib]System.UInt16
      stelem.ref
      ldloc.3
      ldc.i4.3
      ldarg.3
      box [mscorlib]System.UInt16
      stelem.ref
      ldloc.3
      ldc.i4.4
      ldarg.s data
      box native int
      stelem.ref
      ldsfld class [mscorlib]System.Reflection.MethodInfo HpScan3770.Stub::m
      ldnull
      ldloc.3
      callvirt instance object [mscorlib]System.Reflection.MethodBase::Invoke(object, object[])
      unbox.any [mscorlib]System.UInt16
      stloc.s res
      leave.s DONE
    }
    catch [mscorlib]System.Exception
    {
      pop
      ldc.i4.1
      stloc.s res
      leave.s DONE
    }
DONE: ldloc.s res
    ret
  }
}
