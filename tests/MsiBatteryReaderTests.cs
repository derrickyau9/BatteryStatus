using System;
using DerrickBatteryDesk;

static class MsiBatteryReaderTests {
    static byte[] Packet(params byte[] prefix) { var bytes=new byte[32]; Array.Copy(prefix,bytes,prefix.Length); return bytes; }
    static byte[] Current() { return Packet(0x01,0x80,0x16,0x3B,0x00,0xBA,0x16,0xA1,0xF5); }
    static byte[] Voltage() { return Packet(0x01,0x3D,0x0D,0xF1,0x3C,0x05,0x0C,0x50,0x46); }
    static byte[] WithCurrent(int ma) { var bytes=Current(); int raw=ma&0xFFFF; bytes[7]=(byte)(raw&255); bytes[8]=(byte)(raw>>8); return bytes; }
    static BatteryState Native() { return new BatteryState { Present=1,Discharging=1,Maximum=90994,Remaining=66517,Rate=0x80000000 }; }
    public static void Run(Action<bool,string> check) {
        MsiBatterySample sample; var native=Native();
        check(MsiBatteryReader.TryDecode(Current(),Voltage(),Current(),native,15615,out sample) && sample.Valid &&
            sample.RawCurrent==0xF5A1 && sample.CurrentMilliamp==-2655 && sample.VoltageMillivolt==15601 && Math.Abs(sample.DischargeWatts-41.420655)<.000000001,
            "MSI raw 32-byte packet fixture decodes verified 41.420655 W");
        check(sample.TimestampUtc==null && sample.Error==null,"MSI pure decoder does not add wall-clock state to validated sample");
        check(!MsiBatteryReader.TryDecode(new byte[9],Voltage(),Current(),native,15615,out sample) && !sample.Valid,"MSI decoder rejects short block 2");
        check(!MsiBatteryReader.TryDecode(Current(),new byte[9],Current(),native,15615,out sample),"MSI decoder rejects short voltage block");
        check(!MsiBatteryReader.TryDecode(Current(),Voltage(),null,native,15615,out sample),"MSI decoder requires repeat current packet");
        var packet=Current(); packet[0]=0;
        check(!MsiBatteryReader.TryDecode(packet,Voltage(),Current(),native,15615,out sample),"MSI decoder rejects unsuccessful firmware packet");
        packet=Voltage(); packet[31]=1;
        check(!MsiBatteryReader.TryDecode(Current(),packet,Current(),native,15615,out sample),"MSI decoder rejects unexpected shared-buffer tail data");
        check(!MsiBatteryReader.TryDecode(WithCurrent(-1),Voltage(),Current(),native,15615,out sample),"MSI decoder rejects FFFF unknown first current");
        check(!MsiBatteryReader.TryDecode(Current(),Voltage(),WithCurrent(-1),native,15615,out sample),"MSI decoder rejects FFFF unknown repeated current");
        check(!MsiBatteryReader.TryDecode(Current(),Voltage(),WithCurrent(-3156),native,15615,out sample),"MSI decoder rejects current change greater than 500 mA within read transaction");
        check(MsiBatteryReader.TryDecode(Current(),Voltage(),WithCurrent(-3155),native,15615,out sample) && sample.CurrentMilliamp==-3155 && Math.Abs(sample.DischargeWatts-49.221155)<.000000001,
            "MSI decoder accepts 500 mA boundary and computes from latest repeated current");
        check(!MsiBatteryReader.TryDecode(Current(),Voltage(),Current(),native,16102,out sample),"MSI decoder rejects voltage differing from native sensor by more than 500 mV");
        check(MsiBatteryReader.TryDecode(Current(),Voltage(),Current(),native,16101,out sample),"MSI decoder accepts bounded 500 mV voltage difference");
        check(MsiBatteryReader.TryDecode(Current(),Voltage(),Current(),native,null,out sample),"MSI decoder permits unavailable optional native voltage");
        native.Ac=1; check(!MsiBatteryReader.TryDecode(Current(),Voltage(),Current(),native,15615,out sample),"MSI decoder rejects AC state");
        native=Native(); native.Discharging=0; check(!MsiBatteryReader.TryDecode(Current(),Voltage(),Current(),native,15615,out sample),"MSI decoder requires discharging flag");
        native=Native(); native.Charging=1; check(!MsiBatteryReader.TryDecode(Current(),Voltage(),Current(),native,15615,out sample),"MSI decoder rejects contradictory charging flag");
        native=Native(); native.Present=0; check(!MsiBatteryReader.TryDecode(Current(),Voltage(),Current(),native,15615,out sample),"MSI decoder rejects absent battery");
        native=Native();
        check(!MsiBatteryReader.TryDecode(WithCurrent(2655),Voltage(),WithCurrent(2655),native,15615,out sample),"MSI decoder rejects positive current while discharging");
        check(!MsiBatteryReader.TryDecode(WithCurrent(0),Voltage(),WithCurrent(0),native,15615,out sample),"MSI decoder rejects zero current without inventing discharge watts");
        packet=Voltage(); packet[3]=0; packet[4]=0;
        check(!MsiBatteryReader.TryDecode(Current(),packet,Current(),native,null,out sample),"MSI decoder rejects unavailable EC voltage");
        check(!MsiBatteryReader.TryDecode(WithCurrent(-32768),Voltage(),WithCurrent(-32768),native,15615,out sample),"MSI decoder rejects implausible power at signed current boundary");
    }
}
