using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ScreenshotTranslationUiTester;

// Some MonoBehaviour layouts do not match serialized managed references.
// BinaryReader would allocate the declared string length before discovering
// that the bytes cannot fit in this component. Bound the read first; one
// bad instance must not disqualify the other instances of its script.
internal sealed class UnityObjectReader(Stream stream):AssetsFileReader(stream)
{
    public override byte[] ReadBytes(int count)
    {
        if(count<0||count>BaseStream.Length-BaseStream.Position)throw new EndOfStreamException();
        return base.ReadBytes(count);
    }

    internal static AssetTypeValueField ReadObject(AssetsManager manager,AssetsFileInstance instance,AssetFileInfo asset)
    {
        try{return ReadTyped(manager,instance,asset);}
        catch(NullReferenceException error)when(asset.TypeId==114&&error.TargetSite?.DeclaringType?.Assembly is {} source&&
            (source==typeof(AssetsManager).Assembly||source==typeof(MonoCecilTempGenerator).Assembly))
        {
            // When an external script or a managed field type has been stripped
            // the generator can fail before there is any user field to read.
            // Retain only the known native header. The caller can still use an
            // exact built-in layout, or must report incomplete field coverage.
            var basic=manager.GetBaseField(instance,asset,AssetReadFlags.SkipMonoBehaviourFields);
            if(basic is null||basic.IsDummy||basic["m_Script"] is not {IsDummy:false}
                ||basic.Children.Any(c=>c.FieldName is not ("m_GameObject" or "m_Enabled" or "m_Script" or "m_Name")))throw;
            return basic;
        }
    }
    private static AssetTypeValueField ReadTyped(AssetsManager manager,AssetsFileInstance instance,AssetFileInfo asset)
    {
        var file=instance.file;
        if(asset.TypeId!=114||file.Header.Endianness||file.Header.Version<17)
            return manager.GetBaseField(instance,asset);
        long start=asset.GetAbsoluteByteOffset(file);
        if(start<0||asset.ByteSize>32*1024*1024)throw new InvalidDataException();
        if((start&3)!=0)return manager.GetBaseField(instance,asset);
        var template=manager.GetTemplateBaseField(instance,asset);
        int size=checked((int)asset.ByteSize);
        file.Reader.Position=start;
        var bytes=file.Reader.ReadBytes(size);
        if(bytes.Length!=size)throw new EndOfStreamException();
        using var input=new MemoryStream(bytes,false);
        using var reader=new UnityObjectReader(input);
        return template.MakeValue(reader,0L,manager.GetRefTypeManager(instance));
    }
}
