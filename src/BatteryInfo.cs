using System;

namespace DerrickBatteryDesk {
    // Read-only view of the existing power sample. Opening the page never touches hardware.
    internal sealed class BatteryInfo {
        internal double? DesignWh { get; private set; }
        internal double? HealthPercent { get; private set; }
        internal double? VoltageV { get; private set; }
        internal int? Cycles { get; private set; }
        internal double? HoursToFull { get; private set; }

        private BatteryInfo() {}
        internal static BatteryInfo Snapshot(PowerReading r, bool allowDevice) {
            return FromSample(r,allowDevice ? BatteryDevice.Latest : default(BatteryDevice.DeviceSample),DateTime.UtcNow);
        }
        internal static BatteryInfo FromSample(PowerReading r, BatteryDevice.DeviceSample sample, DateTime utc) {
            var info=new BatteryInfo();
            if(r==null || !r.Valid || !(r.FullWh>0 && r.FullWh<2000 && r.RemainingWh>=0 && r.RemainingWh<=r.FullWh))
                return info;

            // The meter only sets ChargeWatts for an unambiguous positive charging rate.
            // This projection assumes the current rate continues. Taper and charge caps can change it.
            double charge=r.ChargeWatts.GetValueOrDefault();
            if(r.Ac && !r.AssistWatts.HasValue && charge>0 && charge<500 && r.FullWh>r.RemainingWh)
                info.HoursToFull=(r.FullWh-r.RemainingWh)/charge;

            // The aggregate fallback can include more than one pack. Accept only matching,
            // fresh single-device metadata, allowing one normal 15-second sampling interval.
            if(!sample.Utc.HasValue || sample.Utc.Value>utc || (utc-sample.Utc.Value).TotalSeconds>20 ||
               r.Ac!=sample.Ac || r.FullWh!=sample.FullMWh/1000.0 || r.RemainingWh!=sample.RemainingMWh/1000.0)
                return info;
            if(sample.DesignMWh>0 && sample.DesignMWh<2000000) {
                info.DesignWh=sample.DesignMWh/1000.0;
                info.HealthPercent=100.0*sample.FullMWh/sample.DesignMWh;
            }
            // Windows returns zero when cycle counting is unavailable.
            if(sample.Cycles>0 && sample.Cycles<=int.MaxValue) info.Cycles=(int)sample.Cycles;
            if(sample.VoltageMv>0 && sample.VoltageMv<uint.MaxValue) info.VoltageV=sample.VoltageMv/1000.0;
            return info;
        }
    }
}
