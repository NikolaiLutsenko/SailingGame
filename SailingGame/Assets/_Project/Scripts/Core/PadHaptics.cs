using System.Runtime.InteropServices;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.DualShock;
using UnityEngine.InputSystem.HID;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;

namespace SailingGame.Core
{
    /// <summary>
    /// The pad's feel (#155, the user 2026-12-14, MECHANICS.md M10.9): the whole pad shakes when the player's ship is hit,
    /// a short knock in the hand of the side whose reload has just finished (the DualSense's motors sit in the left and
    /// the right grip), and the DualSense's R2 is stiff with a click like a gun's trigger while a gun is ready for it
    /// (soft when there is nothing to fire). The DualSense gets its own output report (USB 0x02, Bluetooth 0x31 with its
    /// CRC): Unity's sends the USB one only and has no trigger effects. Any other pad: Unity's SetMotorSpeeds.
    /// Only while the pad is the device in use; quiet in the menus.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    public class PadHaptics : MonoBehaviour
    {
        // the numbers (picked by Claude, the user judges)
        const float HitMin = 0.3f, HitPerShare = 40f;          // strength: 0.3 for a scratch, full at 2.5% of the hull's HP
        const float HitBase = 0.12f, HitPerStrength = 0.3f;    // seconds
        const float KnockStrength = 0.55f, KnockTime = 0.09f;  // a side loaded
        const float SendGap = 0.03f;                           // not more often than this (the pad's report queue)

        // the trigger: the DualSense "weapon" effect — resistance from zone Start to End (of 0..9), then a click
        // the broadside's trigger (user 2026-12-14): hard from 20% of the travel, gives way at 70% — the shot (PlayerShipInput.R2Fire)
        const int WeaponStart = 2, WeaponEnd = 7, WeaponStrength = 8;   // zones 0..9, strength 1..8 (was 3, 6, 7)

        static PadHaptics instance;
        float lowUntil, highUntil, low, high;   // the motors' pulses (left grip low, right grip high)
        float sentLow = -1f, sentHigh = -1f, nextSend;
        int sentTrigger = -1;                    // 0 off, 1 weapon
        byte sequence;
        Gamepad device;
        int reportSize;                          // DualSense: the device's output report length (48 USB, 547 Bluetooth); 0 — not a DualSense
        bool bluetooth;                          // the DualSense's Bluetooth report (0x31, CRC) in place of USB's (0x02)
        int sendsLogged;
        ShipDamage playerDamage;
        ShipCannons playerGuns;
        float nextFind;
        readonly bool[] sideLoaded = { true, true };

        public static void Make(GameObject host)
        {
            if (instance == null) instance = host.AddComponent<PadHaptics>();
        }

        void OnEnable() => ShipDamage.HitDone += OnHit;

        void OnDisable()
        {
            ShipDamage.HitDone -= OnHit;
            Quiet();
        }

        void OnApplicationQuit() => Quiet();

        void OnApplicationFocus(bool focus)
        {
            if (!focus) Quiet();
        }

        /// <summary>A pulse on the motors: the strongest one going wins, each motor till its own end.</summary>
        static void Pulse(float left, float right, float seconds)
        {
            if (instance == null) return;
            float until = Time.unscaledTime + seconds;
            if (left > 0f) { instance.low = Mathf.Max(left, Time.unscaledTime < instance.lowUntil ? instance.low : 0f); instance.lowUntil = Mathf.Max(instance.lowUntil, until); }
            if (right > 0f) { instance.high = Mathf.Max(right, Time.unscaledTime < instance.highUntil ? instance.high : 0f); instance.highUntil = Mathf.Max(instance.highUntil, until); }
        }

        void OnHit(ShipDamage ship, CannonballSystem.ShipHit hit, int killed, float hpLost, int guns, int masts)
        {
            if (ship == null || ship != playerDamage || !PadInput.UsingPad) return;
            float share = hpLost / Mathf.Max(1f, ship.hullHPMax) + 0.01f * (guns + masts);
            float s = Mathf.Clamp(HitMin + share * HitPerShare, HitMin, 1f);
            Pulse(s, s * 0.7f, HitBase + HitPerStrength * s);
        }

        void Update()
        {
            var pad = PadInput.UsingPad ? Gamepad.current : null;
            if (pad != device) { Quiet(); Attach(pad); }
            if (device == null) return;

            if (Time.unscaledTime >= nextFind && (playerDamage == null || playerGuns == null))
            {
                nextFind = Time.unscaledTime + 1f;
                var player = FindAnyObjectByType<PlayerShipInput>();
                playerDamage = player != null ? player.GetComponent<ShipDamage>() : null;
                playerGuns = player != null ? player.GetComponent<ShipCannons>() : null;
            }
            // a side's reload done: a knock in that side's hand
            if (playerGuns != null)
                for (int s = 0; s < 2; s++)
                {
                    bool loaded = playerGuns.ReloadProgress((Broadside)s) >= 1f;
                    if (loaded && !sideLoaded[s] && playerGuns.FirableCount((Broadside)s) > 0)
                        Pulse(s == (int)Broadside.Port ? KnockStrength : 0f, s == (int)Broadside.Starboard ? KnockStrength : 0f, KnockTime);
                    sideLoaded[s] = loaded;
                }

            bool menus = SailingGame.UI.PadNav.Active;
            float now = Time.unscaledTime;
            float l = !menus && now < lowUntil ? low : 0f, h = !menus && now < highUntil ? high : 0f;
            int trigger = !menus && GunLaying.BroadsideArmed ? 1 : 0;
            if ((l != sentLow || h != sentHigh || trigger != sentTrigger) && now >= nextSend)
            {
                nextSend = now + SendGap;
                Send(l, h, trigger);
            }
        }

        void Attach(Gamepad pad)
        {
            device = pad;
            reportSize = 0;
            sentLow = sentHigh = -1f;
            sentTrigger = -1;
            if (pad is DualSenseGamepadHID)
            {
                int size = 48;
                try { size = HID.HIDDeviceDescriptor.FromJson(pad.description.capabilities).outputReportSize; } catch { }
                // Windows writes a HID output report only at the device's whole output length: over Bluetooth it is 547 (the
                // largest report), so the 78 bytes of 0x31 go padded with zeros (#166: sent as 78, nothing reached the pad)
                reportSize = Mathf.Clamp(size, 48, HidOut.MaxReport);
                bluetooth = size >= 78;
                sendsLogged = 0;
                Debug.Log($"[Haptics] {pad.displayName}: own DualSense reports over {(bluetooth ? "Bluetooth" : "USB")} (output report {size} bytes, sent as {reportSize})");
            }
            else if (pad != null) Debug.Log($"[Haptics] {pad.displayName}: motors only (no trigger effects)");
        }

        /// <summary>Everything off on the pad in use (leaving it, the menus, focus lost, quit).</summary>
        void Quiet()
        {
            lowUntil = highUntil = 0f;
            if (device != null && device.added && (sentLow > 0f || sentHigh > 0f || sentTrigger != 0)) Send(0f, 0f, 0);
        }

        void Send(float l, float h, int trigger)
        {
            sentLow = l; sentHigh = h; sentTrigger = trigger;
            if (device == null || !device.added) return;
            if (reportSize == 0) { device.SetMotorSpeeds(l, h); return; }

            // the DualSense output payload (47 bytes): flags, motors, the right trigger's effect at 10..20
            var p = new byte[47];
            p[0] = 0x01 | 0x02 | 0x04;   // rumble on, as the classic motors (no "haptics" audio), the right trigger's effect
            p[2] = (byte)Mathf.RoundToInt(Mathf.Clamp01(h) * 255f);   // right motor
            p[3] = (byte)Mathf.RoundToInt(Mathf.Clamp01(l) * 255f);   // left motor
            if (trigger == 1)
            {
                int zones = (1 << WeaponStart) | (1 << WeaponEnd);
                p[10] = 0x25;   // weapon: resistance from the start zone, a click at the end one
                p[11] = (byte)(zones & 0xff);
                p[12] = (byte)(zones >> 8);
                p[13] = (byte)(WeaponStrength - 1);
            }
            else p[10] = 0x05;   // off: no resistance

            var report = new byte[reportSize];
            if (!bluetooth)
            {
                report[0] = 0x02;
                System.Array.Copy(p, 0, report, 1, 47);
            }
            else
            {
                report[0] = 0x31;
                report[1] = (byte)((sequence++ & 0x0f) << 4);
                report[2] = 0x10;
                System.Array.Copy(p, 0, report, 3, 47);
                uint crc = Crc32(report, 74);
                report[74] = (byte)crc; report[75] = (byte)(crc >> 8); report[76] = (byte)(crc >> 16); report[77] = (byte)(crc >> 24);
            }
            var cmd = HidOut.Create(report);
            long result = device.ExecuteCommand(ref cmd);
            // the first sends and every failure (a few): whether the pad takes the reports at all
            if (sendsLogged < 3 || (result < 0 && sendsLogged < 10))
            {
                sendsLogged++;
                Debug.Log($"[Haptics] report {reportSize} bytes (motors {l:F2} / {h:F2}, trigger {trigger}) → {result}");
            }
        }

        /// <summary>The DualSense's Bluetooth CRC: CRC-32 over 0xA2 (the output header) and the report's first <paramref name="n"/> bytes.</summary>
        static uint Crc32(byte[] data, int n)
        {
            uint crc = 0xffffffffu;
            crc = Step(crc, 0xA2);
            for (int i = 0; i < n; i++) crc = Step(crc, data[i]);
            return ~crc;
        }

        static uint Step(uint crc, byte b)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            return crc;
        }

        /// <summary>A raw HID output report as a device command; its bytes written through a span (no unsafe code).</summary>
        [StructLayout(LayoutKind.Explicit, Size = InputDeviceCommand.BaseCommandSize + MaxReport)]
        struct HidOut : IInputDeviceCommandInfo
        {
            public const int MaxReport = 560;   // the DualSense over Bluetooth on Windows: 547
            static FourCC Type => new FourCC('H', 'I', 'D', 'O');
            public FourCC typeStatic => Type;
            [FieldOffset(0)] public InputDeviceCommand baseCommand;

            public static HidOut Create(byte[] r)
            {
                var cmd = new HidOut { baseCommand = new InputDeviceCommand(Type, InputDeviceCommand.BaseCommandSize + r.Length) };
                var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref cmd, 1));
                new System.ReadOnlySpan<byte>(r).CopyTo(bytes.Slice(InputDeviceCommand.BaseCommandSize));
                return cmd;
            }
        }
    }
}
