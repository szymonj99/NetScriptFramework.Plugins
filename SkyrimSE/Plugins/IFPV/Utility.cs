using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace IFPV
{
    internal static class Utility
    {
        // 1.7 PDB: ThirdPersonState.freeRotationEnabled is at 0xDC.
        private const int FreeRotationEnabledOffset = 0xDC;
        // 1.7 PDB: BSDismemberSkinInstance numPartitions/partitions are at
        // 0x88/0x90.
        private const int SkinPartitionCountOffset = 0x88;
        private const int SkinPartitionPointerOffset = 0x90;

        internal static double RadToDeg(double rad)
        {
            return rad * (180.0 / Math.PI);
        }

        internal static double DegToRad(double deg)
        {
            return deg * (Math.PI / 180.0);
        }

        internal static double ClampToPi(double rad)
        {
            double min = -Math.PI;
            double max = Math.PI;
            //double min = 0.0;
            //double max = Math.PI * 2.0;
            double add = Math.PI * 2.0;

            if(rad < min)
            {
                do
                {
                    rad += add;
                }
                while (rad < min);
            }
            else if(rad > max)
            {
                do
                {
                    rad -= add;
                } while (rad > max);
            }

            return rad;
        }

        internal static uint GetNiAVFlags(NetScriptFramework.SkyrimSE.NiAVObject obj)
        {
            // 1.7 PDB: NiAVObject.flags is at 0xF4; the generated NiAVFlags
            // property exposes the same field.
            return (uint)obj.NiAVFlags;
        }

        internal static void SetNiAVFlags(NetScriptFramework.SkyrimSE.NiAVObject obj, uint flags)
        {
            obj.NiAVFlags = (NetScriptFramework.SkyrimSE.NiAVObjectFlags)flags;
        }

        internal static bool IsFreeRotationEnabled(NetScriptFramework.SkyrimSE.ThirdPersonState third)
        {
            return NetScriptFramework.Memory.ReadUInt8(
                third.Address + FreeRotationEnabledOffset) != 0;
        }

        internal static void GetSkinPartitionData(NetScriptFramework.SkyrimSE.BSDismemberSkinInstance skin, out int count, out IntPtr partitions)
        {
            count = NetScriptFramework.Memory.ReadInt32(
                skin.Address + SkinPartitionCountOffset);
            partitions = NetScriptFramework.Memory.ReadPointer(
                skin.Address + SkinPartitionPointerOffset);
        }

        internal static void ModNiAVFlags(NetScriptFramework.SkyrimSE.NiAVObject obj, uint flags, bool add)
        {
            uint ofl = GetNiAVFlags(obj);
            uint fl = ofl;
            if (add)
                fl |= flags;
            else
                fl &= ~flags;

            if (ofl != fl)
                SetNiAVFlags(obj, fl);
        }

        internal static double ApplyFormula(double ratio, TValue.TweenTypes type)
        {
            if (ratio < 0.0)
                return 0.0;
            if (ratio > 1.0)
                return 1.0;

            switch(type)
            {
                case TValue.TweenTypes.Linear:
                    return ratio;

                case TValue.TweenTypes.Accelerating:
                    return ratio * ratio;

                case TValue.TweenTypes.Decelerating:
                    return Math.Sqrt(ratio);

                case TValue.TweenTypes.AccelAndDecel:
                    return Math.Sin(ratio * Math.PI - Math.PI * 0.5) * 0.5 + 0.5;

                default:
                    return ratio;
            }
        }
    }

    internal static class GameTypeExtensions
    {
        internal static void CopyFrom(this NetScriptFramework.SkyrimSE.NiPoint3 pt, NetScriptFramework.SkyrimSE.NiPoint3 other)
        {
            NetScriptFramework.Memory.Copy(other.Address, pt.Address, 0xC);
        }

        internal static void CopyFrom(this NetScriptFramework.SkyrimSE.NiTransform pt, NetScriptFramework.SkyrimSE.NiTransform other)
        {
            NetScriptFramework.Memory.Copy(other.Address, pt.Address, 0x34);
        }

        internal static void CopyFrom(this NetScriptFramework.SkyrimSE.NiMatrix33 pt, NetScriptFramework.SkyrimSE.NiMatrix33 other)
        {
            NetScriptFramework.Memory.Copy(other.Address, pt.Address, 0x24);
        }
    }
}
