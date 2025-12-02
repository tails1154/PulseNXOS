using System;
using System.Text;
using Cosmos.HAL.BlockDevice;

namespace testOS.FileSystem
{
    public class BadFS
    {
        private BlockDevice device;

        public bool IsMounted { get; private set; }
        public ulong FileSize { get; private set; }

        public BadFS(BlockDevice dev)
        {
            device = dev;
        }

        public bool Detect()
        {
            byte[] header = device.NewBlockArray(1);
            device.ReadBlock(0, 1, ref header);

            string magic = Encoding.ASCII.GetString(header, 0, 6);
            return magic == "BADFS1";
        }

        public void Format()
        {
            byte[] header = device.NewBlockArray(1);

            Array.Copy(Encoding.ASCII.GetBytes("BADFS1"), 0, header, 0, 6);

            BitConverter.GetBytes((ulong)0).CopyTo(header, 6);

            device.WriteBlock(0, 1, ref header);

            IsMounted = true;
            FileSize = 0;
        }

        public void Mount()
        {
            byte[] header = device.NewBlockArray(1);
            device.ReadBlock(0, 1, ref header);

            FileSize = BitConverter.ToUInt64(header, 6);
            IsMounted = true;
        }

        public void WriteFile(byte[] data)
        {
            if (!IsMounted)
                throw new Exception("BadFS not mounted");

            FileSize = (ulong)data.Length;

            byte[] header = device.NewBlockArray(1);
            Array.Copy(Encoding.ASCII.GetBytes("BADFS1"), 0, header, 0, 6);
            BitConverter.GetBytes(FileSize).CopyTo(header, 6);
            device.WriteBlock(0, 1, ref header);

            int blockSize = (int)device.BlockSize;
            ulong blocks = (ulong)((data.Length + blockSize - 1) / blockSize);

            byte[] block = device.NewBlockArray(blocks);
            Array.Copy(data, block, data.Length);

            device.WriteBlock(1, blocks, ref block);
        }

        public byte[] ReadFile()
        {
            if (!IsMounted)
                throw new Exception("BadFS not mounted");

            int blockSize = (int)device.BlockSize;
            ulong blocks = (ulong)((FileSize + (ulong)blockSize - 1) / (ulong)blockSize);

            byte[] data = device.NewBlockArray(blocks);
            device.ReadBlock(1, blocks, ref data);

            byte[] trimmed = new byte[FileSize];
            Array.Copy(data, trimmed, (int)FileSize);

            return trimmed;
        }
    }
}
