using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FreefallGui
{
    // Poll completed 50 ms PCM buffers in submission order. No managed callback on driver threads.
    internal sealed class MicCapture : IDisposable
    {
        [StructLayout(LayoutKind.Sequential, Pack=2)]
        struct Format {
            public ushort tag, channels;
            public uint rate, bytes;
            public ushort align, bits, extra;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Header {
            public IntPtr data;
            public uint size, recorded;
            public IntPtr user;
            public uint flags, loops;
            public IntPtr next, reserved;
        }
        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
        struct Caps {
            public ushort maker, product;
            public uint version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string name;
            public uint formats;
            public ushort channels, reserved;
        }
        const string Lib="winmm.dll";
        [DllImport(Lib)] static extern uint waveInGetNumDevs();
        [DllImport(Lib, CharSet=CharSet.Unicode)] static extern uint waveInGetDevCaps(UIntPtr id, out Caps caps, int size);
        [DllImport(Lib)] static extern uint waveInOpen(out IntPtr device, uint id, ref Format format, IntPtr cb, IntPtr arg, uint flags);
        [DllImport(Lib)] static extern uint waveInPrepareHeader(IntPtr device, IntPtr header, int size);
        [DllImport(Lib)] static extern uint waveInUnprepareHeader(IntPtr device, IntPtr header, int size);
        [DllImport(Lib)] static extern uint waveInAddBuffer(IntPtr device, IntPtr header, int size);
        [DllImport(Lib)] static extern uint waveInStart(IntPtr device);
        [DllImport(Lib)] static extern uint waveInReset(IntPtr device);
        [DllImport(Lib)] static extern uint waveInClose(IntPtr device);
        readonly int size=Marshal.SizeOf(typeof(Header));
        readonly List<IntPtr> buffers=new List<IntPtr>();
        readonly MemoryStream pcm=new MemoryStream();
        IntPtr device;
        int cursor;
        double squares;
        public double Peak { get; private set; }
        public double Rms { get { return Math.Sqrt(squares/Math.Max(1,pcm.Length/2)); } }
        public string Summary { get { return string.Format("{0:F2}s   RMS {1:F6}   peak {2:F4}",pcm.Length/32000.0,Rms,Peak); } }
        public static Dictionary<string,uint> Devices()
        {
            var result=new Dictionary<string,uint>();
            result.Add("Windows default",uint.MaxValue);
            uint count=waveInGetNumDevs();
            for(uint i=0;i<count;i++) {
                Caps c;
                if(waveInGetDevCaps(new UIntPtr(i),out c,Marshal.SizeOf(typeof(Caps)))!=0) continue;
                string label=c.name;
                for(int n=2;result.ContainsKey(label);n++) label=c.name+" ("+n+")";
                result.Add(label,i);
            }
            return result;
        }
        static void Check(uint error,string operation)
        {
            if(error!=0) throw new IOException(operation+" failed (Windows audio "+error+"). Check input device and microphone privacy.");
        }
        public MicCapture(string name)
        {
            uint id;
            if(!Devices().TryGetValue(name,out id)) throw new IOException("Select a connected microphone in Settings.");
            var format=new Format{tag=1,channels=1,rate=16000,bytes=32000,align=2,bits=16};
            Check(waveInOpen(out device,id,ref format,IntPtr.Zero,IntPtr.Zero,0),"Open 16 kHz mono PCM");
            try {
                for(int i=0;i<40;i++) {
                    IntPtr p=Marshal.AllocHGlobal(size+1600);
                    Marshal.StructureToPtr(new Header{data=IntPtr.Add(p,size),size=1600},p,false);
                    uint error=waveInPrepareHeader(device,p,size);
                    if(error!=0) Marshal.FreeHGlobal(p);
                    Check(error,"Prepare input");
                    buffers.Add(p);
                    Check(waveInAddBuffer(device,p,size),"Queue input");
                }
                Check(waveInStart(device),"Start input");
            } catch { Dispose(); throw; }
        }
        public int Poll(bool running=true)
        {
            double level=0;
            for(int i=0;i<buffers.Count;i++) {
                IntPtr p=buffers[cursor];
                Header h=(Header)Marshal.PtrToStructure(p,typeof(Header));
                if((h.flags&1)==0) break;
                if(h.recorded>1600 || h.recorded%2!=0) throw new IOException("Invalid PCM buffer.");
                byte[] data=new byte[h.recorded];
                Marshal.Copy(h.data,data,0,data.Length);
                pcm.Write(data,0,data.Length);
                for(int j=0;j<data.Length;j+=2) {
                    double x=BitConverter.ToInt16(data,j)/32768.0;
                    squares+=x*x;
                    level=Math.Max(level,Math.Abs(x));
                }
                cursor=(cursor+1)%buffers.Count;
                if(running) Check(waveInAddBuffer(device,p,size),"Continue input");
            }
            Peak=Math.Max(Peak,level);
            return (int)(100*Math.Pow(level,0.4));
        }
        public byte[] Finish()
        {
            try {
                Check(waveInReset(device),"Finish input");
                Poll(false);
                if(pcm.Length<3200) throw new IOException("Less than 100 ms captured. "+Summary);
                using(var output=new MemoryStream())
                using(var w=new BinaryWriter(output)) {
                    w.Write("RIFF".ToCharArray()); w.Write((int)pcm.Length+36);
                    w.Write("WAVEfmt ".ToCharArray()); w.Write(16);
                    w.Write((short)1); w.Write((short)1); w.Write(16000); w.Write(32000);
                    w.Write((short)2); w.Write((short)16);
                    w.Write("data".ToCharArray()); w.Write((int)pcm.Length); pcm.WriteTo(output);
                    return output.ToArray();
                }
            } finally { Dispose(); }
        }
        public void Dispose()
        {
            if(device==IntPtr.Zero) return;
            waveInReset(device);
            foreach(IntPtr p in buffers)
                if(waveInUnprepareHeader(device,p,size)==0) Marshal.FreeHGlobal(p);
            buffers.Clear();
            waveInClose(device);
            device=IntPtr.Zero;
        }
    }
}
