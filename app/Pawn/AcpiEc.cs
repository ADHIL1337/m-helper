using System.Reflection;

namespace PawnIO
{
    // Byte access to the ACPI embedded controller (ports 0x62 / 0x66) through PawnIO's LpcACPIEC module.
    public sealed class AcpiEc : IDisposable, GHelper.Intel.IEc
    {
        private const ulong DataPort = 0x62, CommandPort = 0x66;
        private const byte CmdRead = 0x80, CmdWrite = 0x81;
        private const byte OutputFull = 0x01, InputFull = 0x02;

        private readonly PawnIOWrapper _io = new();
        // Shared with other hardware tools so EC transactions don't interleave
        private readonly Mutex _mutex = new(false, @"Global\Access_EC");

        public bool Initialize()
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("GHelper.LpcACPIEC.bin");
            if (stream is null) return false; // Pawn\LpcACPIEC.bin was missing at build time
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return _io.Connect() == PawnIOWrapper.ConnectResult.OK && _io.LoadModule(ms.ToArray());
        }

        public bool Read(byte address, out byte value)
        {
            byte result = 0;
            bool ok = Locked(() => Send(CommandPort, CmdRead)
                                   && Send(DataPort, address)
                                   && Wait(OutputFull, true)
                                   && In(DataPort, out result));
            value = result;
            return ok;
        }

        public bool Write(byte address, byte value)
            => Locked(() => Send(CommandPort, CmdWrite)
                            && Send(DataPort, address)
                            && Send(DataPort, value)
                            && Wait(InputFull, false));

        private bool Locked(Func<bool> transaction)
        {
            bool owned = false;
            try
            {
                try { owned = _mutex.WaitOne(1000); }
                catch (AbandonedMutexException) { owned = true; }
                if (!owned) return false;

                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (transaction()) return true;
                    Thread.Sleep(10);
                }
                return false;
            }
            finally
            {
                if (owned) _mutex.ReleaseMutex();
            }
        }

        private bool Send(ulong port, byte value)
            => Wait(InputFull, false) && _io.Execute("ioctl_pio_write", new ulong[] { port, value }, null);

        private bool In(ulong port, out byte value)
        {
            var output = new ulong[1];
            bool ok = _io.Execute("ioctl_pio_read", new ulong[] { port }, output);
            value = (byte)output[0];
            return ok;
        }

        private bool Wait(byte flag, bool set)
        {
            long end = Environment.TickCount64 + 50;
            do
            {
                if (!In(CommandPort, out byte status)) return false;
                if (((status & flag) != 0) == set) return true;
                Thread.Sleep(0);
            } while (Environment.TickCount64 < end);
            return false;
        }

        public void Dispose()
        {
            _io.Dispose();
            _mutex.Dispose();
        }
    }
}
