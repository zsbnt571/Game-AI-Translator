using System.Globalization;
using System.Runtime.InteropServices;

namespace ScreenshotTranslationUiTester;

internal static class QuantityAgreement
{
    [DllImport("icu.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern IntPtr uplrules_open([MarshalAs(UnmanagedType.LPStr)]string locale,ref int error);
    [DllImport("icu.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern void uplrules_close(IntPtr rules);
    [DllImport("icu.dll",CallingConvention=CallingConvention.Cdecl)]
    private static extern int uplrules_select(IntPtr rules,double number,[Out,MarshalAs(UnmanagedType.LPArray,ArraySubType=UnmanagedType.U2)]char[] keyword,int capacity,ref int error);
    internal static string Key(IEnumerable<string> values,string target)
    {
        var numbers=values.ToArray();
        string exact=":"+string.Join(",",numbers);
        IntPtr rules=IntPtr.Zero;
        try{
            int error=0;rules=uplrules_open(FusionConfiguration.NormalizeLanguage(target),ref error);
            if(rules==IntPtr.Zero||error>0)return exact;
            var categories=new List<string>();
            foreach(string number in numbers){
                if(!double.TryParse(number,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double n))return exact;
                var word=new char[24];int length=uplrules_select(rules,n,word,word.Length,ref error);
                if(error>0||length<1||length>=word.Length)return exact;
                categories.Add(new string(word,0,length));
            }
            return ":"+string.Join(",",categories);
        }
        catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException){return exact;}
        finally{if(rules!=IntPtr.Zero)uplrules_close(rules);}
    }
}