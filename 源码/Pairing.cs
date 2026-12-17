using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace FreeClip
{
    // Resolve a paired classic Bluetooth radio to this PC's audio device container.
    static class Pairing
    {
        const uint EnumeratorFilter = 1;
        const uint GuidType = 13;
        [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
        static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
        static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] ids, uint length, uint flags);
        [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
        static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
        static extern uint CM_Get_DevNode_PropertyW(uint node, ref Key key, out uint type, out Guid value, ref uint size, uint flags);

        internal static bool Match(string name)
        {
            if (String.IsNullOrWhiteSpace(name)) return false;
            string model = name.Trim().Replace(" ", "");
            return model.Equals("HUAWEIFreeClip2", StringComparison.OrdinalIgnoreCase) ||
                model.Equals("FreeClip2", StringComparison.OrdinalIgnoreCase);
        }

        internal static Guid Container(ulong address)
        {
            uint length;
            if (CM_Get_Device_ID_List_SizeW(out length,"BTHENUM",EnumeratorFilter)!=0 || length<2) return Guid.Empty;
            var ids = new char[length];
            if (CM_Get_Device_ID_ListW("BTHENUM",ids,length,EnumeratorFilter)!=0) return Guid.Empty;
            string prefix = @"BTHENUM\DEV_" + address.ToString("X12") + @"\";
            var key = new Key { Set = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), Id = 2 };
            foreach (string id in new string(ids).Split('\0'))
            {
                if (!id.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) continue;
                uint node, type, size = 16;
                Guid value;
                if (CM_Locate_DevNodeW(out node,id,0)==0 &&
                    CM_Get_DevNode_PropertyW(node,ref key,out type,out value,ref size,0)==0 &&
                    type==GuidType && size==16 && value!=Guid.Empty) return value;
            }
            return Guid.Empty;
        }

        internal static Headset Resolve(HashSet<ulong> matches, Func<ulong,Guid> lookup, out string status)
        {
            if (matches.Count != 1)
            {
                status = matches.Count == 0 ? "等待配对 FreeClip 2" : "检测到多副 FreeClip 2，未自动选择";
                return null;
            }
            foreach (ulong address in matches)
            {
                Guid container = lookup(address);
                if (container == Guid.Empty) break;
                status = "正在检测";
                return new Headset(container, address);
            }
            status = "等待 Windows 识别耳机";
            return null;
        }

        public static Headset Discover(out string status)
        {
            return Resolve(Bluetooth.FreeClips(), Container, out status);
        }
    }
}
