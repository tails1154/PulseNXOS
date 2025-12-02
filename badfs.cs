using System;
using System.Text;
using Cosmos.HAL.BlockDevice;

namespace testOS.FileSystem
{
    // Very small multi-file filesystem with a tiny FAT.
    // Layout:
    //  block 0 = header (magic, params)
    //  block 1 = directory (16 entries, 32 bytes each)
    //  block 2 = FAT (128 entries, 4 bytes each -> supports 128 data blocks)
    //  block 3.. = data region (dataStart = 3)
    //
    // Limitations: small, demo educational FS. No directories, no fragmentation minimization.
    public class BadFS2
    {
        private BlockDevice device;
        private const string MAGIC = "BADFS2";
        private const uint FAT_EOC = 0xFFFFFFFF; // end-of-chain marker
        private const uint FAT_FREE = 0x00000000; // free marker

        // Layout constants (kept small for simplicity)
        private const ulong HEADER_LBA = 0;
        private const ulong DIR_LBA = 1;
        private const ulong FAT_LBA = 2;
        private const ulong DATA_START_LBA = 3;

        // Directory entry layout
        // filename: 16 bytes (ASCII, null-padded)
        // startIdx: 4 bytes (uint)
        // size: 4 bytes (uint)
        // reserved: 8 bytes
        private const int DIR_ENTRY_SIZE = 32;
        private const int DIR_ENTRIES_PER_BLOCK = 16;

        // FAT entries per block
        private const int FAT_ENTRIES_PER_BLOCK = 128; // 512 / 4

        public BadFS2(BlockDevice dev)
        {
            device = dev;
        }

        // --- Format: writes header, zeroes directory and FAT
        public void Format()
        {
            // header
            var header = device.NewBlockArray(1);
            Array.Clear(header, 0, header.Length);
            Array.Copy(Encoding.ASCII.GetBytes(MAGIC), 0, header, 0, MAGIC.Length);
            // version (2 bytes)
            header[6] = 0x01;
            header[7] = 0x00;
            // put counts (for clarity; not strictly used)
            BitConverter.GetBytes((uint)DIR_ENTRIES_PER_BLOCK).CopyTo(header, 8); // dir count
            BitConverter.GetBytes((uint)FAT_ENTRIES_PER_BLOCK).CopyTo(header, 12); // fat count
            BitConverter.GetBytes((uint)DATA_START_LBA).CopyTo(header, 16); // data start block
            device.WriteBlock(HEADER_LBA, 1, ref header);

            // clear directory block
            var dir = device.NewBlockArray(1);
            Array.Clear(dir, 0, dir.Length);
            device.WriteBlock(DIR_LBA, 1, ref dir);

            // clear fat block (mark all entries free)
            var fat = device.NewBlockArray(1);
            for (int i = 0; i < FAT_ENTRIES_PER_BLOCK; i++)
            {
                BitConverter.GetBytes((uint)FAT_FREE).CopyTo(fat, i * 4);
            }
            device.WriteBlock(FAT_LBA, 1, ref fat);
        }

        // --- Helper: check signature
        public bool Detect()
        {
            var header = device.NewBlockArray(1);
            device.ReadBlock(HEADER_LBA, 1, ref header);
            string magic = Encoding.ASCII.GetString(header, 0, MAGIC.Length);
            return magic == MAGIC;
        }

        // --- List files
        public string[] ListFiles()
        {
            var dirBlock = device.NewBlockArray(1);
            device.ReadBlock(DIR_LBA, 1, ref dirBlock);

            var names = new System.Collections.Generic.List<string>();
            for (int i = 0; i < DIR_ENTRIES_PER_BLOCK; i++)
            {
                int baseOff = i * DIR_ENTRY_SIZE;
                // read filename
                int nameLen = 0;
                for (int j = 0; j < 16; j++)
                {
                    if (dirBlock[baseOff + j] == 0) break;
                    nameLen++;
                }
                if (nameLen == 0) continue; // empty slot
                string name = Encoding.ASCII.GetString(dirBlock, baseOff, nameLen);
                names.Add(name);
            }
            return names.ToArray();
        }

        // --- Create/Write file (overwrite if exists)
        public void WriteFile(string name, byte[] data)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            if (name.Length == 0 || name.Length > 15) throw new ArgumentException("name length 1..15");
            if (data == null) data = new byte[0];

            // read dir and fat
            var dirBlock = device.NewBlockArray(1);
            device.ReadBlock(DIR_LBA, 1, ref dirBlock);

            var fatBlock = device.NewBlockArray(1);
            device.ReadBlock(FAT_LBA, 1, ref fatBlock);

            // get FAT entries as uint[]
            uint[] fat = new uint[FAT_ENTRIES_PER_BLOCK];
            for (int i = 0; i < FAT_ENTRIES_PER_BLOCK; i++)
                fat[i] = BitConverter.ToUInt32(fatBlock, i * 4);

            // delete existing entry if present
            int existingIdx = FindDirIndex(dirBlock, name);
            if (existingIdx >= 0)
            {
                // free chain
                uint start = BitConverter.ToUInt32(dirBlock, existingIdx * DIR_ENTRY_SIZE + 16);
                FreeChain(fat, start);
                // clear dir entry
                ClearDirEntry(dirBlock, existingIdx);
            }

            // how many blocks needed
            int bs = (int)device.BlockSize;
            int blocksNeeded = (data.Length + bs - 1) / bs;
            if (blocksNeeded == 0) blocksNeeded = 1; // at least one block to store zero-length file

            // allocate blocks (not necessarily contiguous)
            int[] allocated = AllocateBlocks(fat, blocksNeeded);
            if (allocated == null)
                throw new Exception("No space");

            // write data blocks
            int off = 0;
            for (int i = 0; i < allocated.Length; i++)
            {
                int idx = allocated[i]; // relative index (0..FAT_ENTRIES_PER_BLOCK-1)
                ulong diskBlock = DATA_START_LBA + (ulong)idx;
                var outBlock = device.NewBlockArray(1);
                Array.Clear(outBlock, 0, outBlock.Length);

                int copyLen = Math.Min(bs, data.Length - off);
                if (copyLen > 0)
                {
                    Array.Copy(data, off, outBlock, 0, copyLen);
                    off += copyLen;
                }
                device.WriteBlock(diskBlock, 1, ref outBlock);
            }

            // update FAT chain
            for (int i = 0; i < allocated.Length; i++)
            {
                uint cur = (uint)allocated[i];
                uint next = (i == allocated.Length - 1) ? FAT_EOC : (uint)allocated[i + 1];
                fat[allocated[i]] = next;
            }

            // write back FAT block
            var newFatBlock = device.NewBlockArray(1);
            for (int i = 0; i < FAT_ENTRIES_PER_BLOCK; i++)
                BitConverter.GetBytes(fat[i]).CopyTo(newFatBlock, i * 4);
            device.WriteBlock(FAT_LBA, 1, ref newFatBlock);

            // find a free dir entry
            int dirIdx = existingIdx >= 0 ? existingIdx : FindFreeDirIndex(dirBlock);
            if (dirIdx < 0) throw new Exception("Directory full");

            // write dir entry: name(16), startIdx(4), size(4), reserved(8)
            int baseOffset = dirIdx * DIR_ENTRY_SIZE;
            byte[] nameBytes = Encoding.ASCII.GetBytes(name);
            Array.Clear(dirBlock, baseOffset, DIR_ENTRY_SIZE);
            Array.Copy(nameBytes, 0, dirBlock, baseOffset, Math.Min(16, nameBytes.Length));
            BitConverter.GetBytes((uint)allocated[0]).CopyTo(dirBlock, baseOffset + 16);
            BitConverter.GetBytes((uint)data.Length).CopyTo(dirBlock, baseOffset + 20);
            device.WriteBlock(DIR_LBA, 1, ref dirBlock);
        }

        // --- Read file by name
        public byte[] ReadFile(string name)
        {
            var dirBlock = device.NewBlockArray(1);
            device.ReadBlock(DIR_LBA, 1, ref dirBlock);

            int idx = FindDirIndex(dirBlock, name);
            if (idx < 0) throw new Exception("Not found");

            uint start = BitConverter.ToUInt32(dirBlock, idx * DIR_ENTRY_SIZE + 16);
            uint size = BitConverter.ToUInt32(dirBlock, idx * DIR_ENTRY_SIZE + 20);

            // load FAT
            var fatBlock = device.NewBlockArray(1);
            device.ReadBlock(FAT_LBA, 1, ref fatBlock);
            uint[] fat = new uint[FAT_ENTRIES_PER_BLOCK];
            for (int i = 0; i < FAT_ENTRIES_PER_BLOCK; i++)
                fat[i] = BitConverter.ToUInt32(fatBlock, i * 4);

            int bs = (int)device.BlockSize;
            byte[] result = new byte[size];
            int outOff = 0;
            uint cur = start;
            while (cur != FAT_EOC)
            {
                ulong diskBlock = DATA_START_LBA + cur;
                var block = device.NewBlockArray(1);
                device.ReadBlock(diskBlock, 1, ref block);
                int copyLen = Math.Min(bs, (int)(size - (ulong)outOff));
                Array.Copy(block, 0, result, outOff, copyLen);
                outOff += copyLen;
                cur = fat[cur];
            }
            return result;
        }

        // --- Delete file
        public void DeleteFile(string name)
        {
            var dirBlock = device.NewBlockArray(1);
            device.ReadBlock(DIR_LBA, 1, ref dirBlock);

            int idx = FindDirIndex(dirBlock, name);
            if (idx < 0) throw new Exception("Not found");

            uint start = BitConverter.ToUInt32(dirBlock, idx * DIR_ENTRY_SIZE + 16);

            // load fat
            var fatBlock = device.NewBlockArray(1);
            device.ReadBlock(FAT_LBA, 1, ref fatBlock);
            uint[] fat = new uint[FAT_ENTRIES_PER_BLOCK];
            for (int i = 0; i < FAT_ENTRIES_PER_BLOCK; i++)
                fat[i] = BitConverter.ToUInt32(fatBlock, i * 4);

            FreeChain(fat, start);

            // write fat back
            var newFatBlock = device.NewBlockArray(1);
            for (int i = 0; i < FAT_ENTRIES_PER_BLOCK; i++)
                BitConverter.GetBytes(fat[i]).CopyTo(newFatBlock, i * 4);
            device.WriteBlock(FAT_LBA, 1, ref newFatBlock);

            // clear directory entry
            ClearDirEntry(dirBlock, idx);
            device.WriteBlock(DIR_LBA, 1, ref dirBlock);
        }

        // --- helpers

        private int FindDirIndex(byte[] dirBlock, string name)
        {
            for (int i = 0; i < DIR_ENTRIES_PER_BLOCK; i++)
            {
                int baseOff = i * DIR_ENTRY_SIZE;
                // check name bytes
                bool empty = true;
                for (int j = 0; j < 16; j++)
                {
                    if (dirBlock[baseOff + j] != 0) { empty = false; break; }
                }
                if (empty) continue;
                // read name
                int nameLen = 0;
                for (int j = 0; j < 16; j++)
                {
                    if (dirBlock[baseOff + j] == 0) break;
                    nameLen++;
                }
                string curName = Encoding.ASCII.GetString(dirBlock, baseOff, nameLen);
                if (curName == name) return i;
            }
            return -1;
        }

        private int FindFreeDirIndex(byte[] dirBlock)
        {
            for (int i = 0; i < DIR_ENTRIES_PER_BLOCK; i++)
            {
                int baseOff = i * DIR_ENTRY_SIZE;
                bool empty = true;
                for (int j = 0; j < 16; j++)
                {
                    if (dirBlock[baseOff + j] != 0) { empty = false; break; }
                }
                if (empty) return i;
            }
            return -1;
        }

        private void ClearDirEntry(byte[] dirBlock, int idx)
        {
            int baseOff = idx * DIR_ENTRY_SIZE;
            for (int i = 0; i < DIR_ENTRY_SIZE; i++) dirBlock[baseOff + i] = 0;
        }

        // allocate `count` free entries in the FAT (returns indices)
        private int[] AllocateBlocks(uint[] fat, int count)
        {
            var found = new System.Collections.Generic.List<int>();
            for (int i = 0; i < FAT_ENTRIES_PER_BLOCK && found.Count < count; i++)
            {
                if (fat[i] == FAT_FREE) found.Add(i);
            }
            if (found.Count < count) return null;
            return found.ToArray();
        }

        // free chain starting from startIdx (relative index)
        private void FreeChain(uint[] fat, uint start)
        {
            if (start == FAT_FREE) return;
            uint cur = start;
            while (cur != FAT_EOC)
            {
                uint next = fat[cur];
                fat[cur] = FAT_FREE;
                if (next == FAT_EOC) break;
                cur = next;
            }
        }
    }
}
