using System;
using System.Text;
using Cosmos.HAL.BlockDevice;

namespace testOS.FileSystem
{
    // BadFS3: tiny hierarchical FS with directory entries and a small FAT.
    // Layout:
    //  block 0 = header
    //  block 1 = directory table (8 entries, 64 bytes each)
    //  block 2 = FAT (128 entries, 4 bytes each)
    //  block 3.. = data region (DATA_START_LBA)
    //
    // Directory entry layout (64 bytes):
    //  0..31   : name (ASCII, null-padded, up to 31 chars)
    //  32..35  : parent index (uint) -- index into directory table (0 is root)
    //  36      : isDirectory (byte: 1 = dir, 0 = file)
    //  37..40  : start block (uint) -- index into FAT (relative)
    //  41..44  : size (uint) -- for files
    //  45..63  : reserved
    public class BadFS3
    {
        private BlockDevice device;
        private const string MAGIC = "BADFS3";
        private const uint FAT_EOC = 0xFFFFFFFF;
        private const uint FAT_FREE = 0x00000000;

        private const ulong HEADER_LBA = 0;
        private const ulong DIR_LBA = 1;
        private const ulong FAT_LBA = 2;
        private const ulong DATA_START_LBA = 3;

        private const int DIR_ENTRY_SIZE = 64;
        private const int DIR_ENTRIES_PER_BLOCK = 8; // 512 / 64
        private const int NAME_MAX = 31;

        private const int FAT_ENTRIES_PER_BLOCK = 128; // 512 / 4

        public BadFS3(BlockDevice dev)
        {
            device = dev;
        }

        // format disk: create header, clear dir table and fat, create root dir entry (index 0)
        public void Format()
        {
            var header = device.NewBlockArray(1);
            Array.Clear(header, 0, header.Length);
            Array.Copy(Encoding.ASCII.GetBytes(MAGIC), 0, header, 0, MAGIC.Length);
            header[6] = 0x03; header[7] = 0x00; // version 3
            BitConverter.GetBytes((uint)DIR_ENTRIES_PER_BLOCK).CopyTo(header, 8);
            BitConverter.GetBytes((uint)FAT_ENTRIES_PER_BLOCK).CopyTo(header, 12);
            BitConverter.GetBytes((uint)DATA_START_LBA).CopyTo(header, 16);
            device.WriteBlock(HEADER_LBA, 1, ref header);

            // clear directory block
            var dir = device.NewBlockArray(1);
            Array.Clear(dir, 0, dir.Length);

            // create root entry at index 0
            WriteDirEntryRaw(dir, 0, "\\", 0, true, 0, 0);
            device.WriteBlock(DIR_LBA, 1, ref dir);

            // clear FAT (mark free)
            var fatBlock = device.NewBlockArray(1);
            for (int i = 0; i < FAT_ENTRIES_PER_BLOCK; i++)
                BitConverter.GetBytes((uint)FAT_FREE).CopyTo(fatBlock, i * 4);
            device.WriteBlock(FAT_LBA, 1, ref fatBlock);
        }

        public bool Detect()
        {
            var header = device.NewBlockArray(1);
            device.ReadBlock(HEADER_LBA, 1, ref header);
            var magic = Encoding.ASCII.GetString(header, 0, MAGIC.Length);
            return magic == MAGIC;
        }

        // mkdir: creates directory at path (path must start with '\')
        public void CreateDirectory(string path)
        {
            var (parentIdx, name) = ResolveParent(path);
            if (name == null) throw new Exception("Invalid path");

            var dirBlock = device.NewBlockArray(1);
            device.ReadBlock(DIR_LBA, 1, ref dirBlock);

            // ensure name not exists under parent
            for (int i = 0; i < DIR_ENTRIES_PER_BLOCK; i++)
            {
                int baseOff = i * DIR_ENTRY_SIZE;
                uint pIdx = BitConverter.ToUInt32(dirBlock, baseOff + 32);
                if (pIdx != (uint)parentIdx) continue;
                string curName = ReadName(dirBlock, baseOff);
                if (curName == name) throw new Exception("Already exists");
            }

            int free = FindFreeDirIndex(dirBlock);
            if (free < 0) throw new Exception("Directory table full");

            WriteDirEntryRaw(dirBlock, free, name, (uint)parentIdx, true, 0, 0);
            device.WriteBlock(DIR_LBA, 1, ref dirBlock);
        }

        // ls: list entries in directory (path defaults to "\")
        public string[] ListDirectory(string path = "\\")
        {
            int idx = ResolvePathToIndex(path);
            if (idx < 0) throw new Exception("Not found");

            var dirBlock = device.NewBlockArray(1);
            device.ReadBlock(DIR_LBA, 1, ref dirBlock);

            var names = new System.Collections.Generic.List<string>();
            for (int i = 0; i < DIR_ENTRIES_PER_BLOCK; i++)
            {
                int baseOff = i * DIR_ENTRY_SIZE;
                uint pIdx = BitConverter.ToUInt32(dirBlock, baseOff + 32);
                if (pIdx != (uint)idx) continue;
                string name = ReadName(dirBlock, baseOff);
                if (string.IsNullOrEmpty(name)) continue;
                byte isDir = dirBlock[baseOff + 36];
                names.Add((isDir == 1 ? "<DIR> " : "      ") + name);
            }
            return names.ToArray();
        }

        // write file at path (overwrite if exists). path contains directory + filename.
        public void WriteFile(string path, byte[] data)
        {
            if (data == null) data = new byte[0];
            var (parentIdx, name) = ResolveParent(path);
            if (name == null) throw new Exception("Invalid path");

            var dirBlock = device.NewBlockArray(1);
            device.ReadBlock(DIR_LBA, 1, ref dirBlock);

            var fatBlock = device.NewBlockArray(1);
            device.ReadBlock(FAT_LBA, 1, ref fatBlock);
            uint[] fat = ReadFat(fatBlock);

            int existing = FindEntryIndexUnderParent(dirBlock, parentIdx, name);
            if (existing >= 0)
            {
                // if directory, fail
                if (dirBlock[existing * DIR_ENTRY_SIZE + 36] == 1) throw new Exception("Is a directory");
                // free old chain
                uint start = BitConverter.ToUInt32(dirBlock, existing * DIR_ENTRY_SIZE + 37);
                FreeChain(fat, start);
                ClearDirEntry(dirBlock, existing);
            }

            int bs = (int)device.BlockSize;
            int blocksNeeded = (data.Length + bs - 1) / bs;
            if (blocksNeeded == 0) blocksNeeded = 1;

            int[] allocated = AllocateBlocks(fat, blocksNeeded);
            if (allocated == null) throw new Exception("No space");

            // write blocks
            int off = 0;
            for (int i = 0; i < allocated.Length; i++)
            {
                ulong diskBlock = DATA_START_LBA + (ulong)allocated[i];
                var outBlock = device.NewBlockArray(1);
                Array.Clear(outBlock, 0, outBlock.Length);
                int copyLen = Math.Min(bs, data.Length - off);
                if (copyLen > 0) { Array.Copy(data, off, outBlock, 0, copyLen); off += copyLen; }
                device.WriteBlock(diskBlock, 1, ref outBlock);
            }

            // update fat chain
            for (int i = 0; i < allocated.Length; i++)
            {
                uint next = (i == allocated.Length - 1) ? FAT_EOC : (uint)allocated[i + 1];
                fat[allocated[i]] = next;
            }

            // write fat back
            var newFatBlock = device.NewBlockArray(1);
            for (int i = 0; i < FAT_ENTRIES_PER_BLOCK; i++) BitConverter.GetBytes(fat[i]).CopyTo(newFatBlock, i * 4);
            device.WriteBlock(FAT_LBA, 1, ref newFatBlock);

            // write dir entry
            int dirIdx = existing >= 0 ? existing : FindFreeDirIndex(dirBlock);
            if (dirIdx < 0) throw new Exception("Directory full");
            WriteDirEntryRaw(dirBlock, dirIdx, name, (uint)parentIdx, false, (uint)allocated[0], (uint)data.Length);
            device.WriteBlock(DIR_LBA, 1, ref dirBlock);
        }

        public byte[] ReadFile(string path)
        {
            int entryIdx = ResolvePathToIndex(path);
            if (entryIdx < 0) throw new Exception("Not found");

            var dirBlock = device.NewBlockArray(1);
            device.ReadBlock(DIR_LBA, 1, ref dirBlock);

            int baseOff = entryIdx * DIR_ENTRY_SIZE;
            byte isDir = dirBlock[baseOff + 36];
            if (isDir == 1) throw new Exception("Is a directory");

            uint start = BitConverter.ToUInt32(dirBlock, baseOff + 37);
            uint size = BitConverter.ToUInt32(dirBlock, baseOff + 41);

            var fatBlock = device.NewBlockArray(1);
            device.ReadBlock(FAT_LBA, 1, ref fatBlock);
            uint[] fat = ReadFat(fatBlock);

            int bs = (int)device.BlockSize;
            byte[] outBuff = new byte[size];
            int outOff = 0;
            uint cur = start;
            while (cur != FAT_EOC)
            {
                ulong diskBlock = DATA_START_LBA + cur;
                var b = device.NewBlockArray(1);
                device.ReadBlock(diskBlock, 1, ref b);
                int copyLen = Math.Min(bs, (int)(size - (uint)outOff));
                Array.Copy(b, 0, outBuff, outOff, copyLen);
                outOff += copyLen;
                cur = fat[cur];
            }
            return outBuff;
        }

        public void Delete(string path)
        {
            int entryIdx = ResolvePathToIndex(path);
            if (entryIdx < 0) throw new Exception("Not found");

            var dirBlock = device.NewBlockArray(1);
            device.ReadBlock(DIR_LBA, 1, ref dirBlock);

            int baseOff = entryIdx * DIR_ENTRY_SIZE;
            byte isDir = dirBlock[baseOff + 36];
            if (isDir == 1)
            {
                // ensure empty
                for (int i = 0; i < DIR_ENTRIES_PER_BLOCK; i++)
                {
                    int bo = i * DIR_ENTRY_SIZE;
                    uint p = BitConverter.ToUInt32(dirBlock, bo + 32);
                    if (p == (uint)entryIdx) throw new Exception("Directory not empty");
                }
                ClearDirEntry(dirBlock, entryIdx);
                device.WriteBlock(DIR_LBA, 1, ref dirBlock);
                return;
            }
            // file: free chain + clear entry
            uint start = BitConverter.ToUInt32(dirBlock, baseOff + 37);
            var fatBlock = device.NewBlockArray(1);
            device.ReadBlock(FAT_LBA, 1, ref fatBlock);
            uint[] fat = ReadFat(fatBlock);
            FreeChain(fat, start);
            var newFatBlock = device.NewBlockArray(1);
            for (int i = 0; i < FAT_ENTRIES_PER_BLOCK; i++) BitConverter.GetBytes(fat[i]).CopyTo(newFatBlock, i * 4);
            device.WriteBlock(FAT_LBA, 1, ref newFatBlock);
            ClearDirEntry(dirBlock, entryIdx);
            device.WriteBlock(DIR_LBA, 1, ref dirBlock);
        }

        // ----- Helpers -----

        // resolve parent directory index and name (for a path such as \a\b\file.txt -> parent index of \a\b and name = file.txt)
        private (int parentIdx, string name) ResolveParent(string path)
        {
            if (string.IsNullOrEmpty(path)) return (-1, null);
            path = path.Replace('/', '\\');
            if (!path.StartsWith("\\")) throw new Exception("Path must start with '\\'");
            path = path.TrimEnd('\\');
            if (path == "\\") return (0, null);

            int last = path.LastIndexOf('\\');
            string parentPath = path.Substring(0, last == 0 ? 1 : last);
            string name = path.Substring(last + 1);
            if (name.Length == 0) return (-1, null);

            int pIdx = ResolvePathToIndex(parentPath);
            return (pIdx, name);
        }

        // resolves a full path to a directory table index
        private int ResolvePathToIndex(string path)
        {
            if (string.IsNullOrEmpty(path)) return -1;
            path = path.Replace('/', '\\');
            if (!path.StartsWith("\\")) throw new Exception("Path must start with '\\'");
            path = path.TrimEnd('\\');
            if (path == "\\") return 0;

            var parts = path.Substring(1).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            var dirBlock = device.NewBlockArray(1);
            device.ReadBlock(DIR_LBA, 1, ref dirBlock);

            int curIdx = 0; // start root
            foreach (var p in parts)
            {
                bool found = false;
                for (int i = 0; i < DIR_ENTRIES_PER_BLOCK; i++)
                {
                    int bo = i * DIR_ENTRY_SIZE;
                    uint parent = BitConverter.ToUInt32(dirBlock, bo + 32);
                    if (parent != (uint)curIdx) continue;
                    string name = ReadName(dirBlock, bo);
                    if (name == p)
                    {
                        curIdx = i;
                        found = true;
                        break;
                    }
                }
                if (!found) return -1;
            }
            return curIdx;
        }

        private string ReadName(byte[] dirBlock, int baseOff)
        {
            int nameLen = 0;
            for (int j = 0; j < NAME_MAX; j++)
            {
                if (dirBlock[baseOff + j] == 0) break;
                nameLen++;
            }
            if (nameLen == 0) return null;
            return Encoding.ASCII.GetString(dirBlock, baseOff, nameLen);
        }

        private void WriteDirEntryRaw(byte[] dirBlock, int idx, string name, uint parentIdx, bool isDir, uint start, uint size)
        {
            int baseOff = idx * DIR_ENTRY_SIZE;
            // clear
            for (int i = 0; i < DIR_ENTRY_SIZE; i++) dirBlock[baseOff + i] = 0;
            // name
            var nb = Encoding.ASCII.GetBytes(name);
            int n = Math.Min(NAME_MAX, nb.Length);
            Array.Copy(nb, 0, dirBlock, baseOff, n);
            // parent
            BitConverter.GetBytes(parentIdx).CopyTo(dirBlock, baseOff + 32);
            // isDir
            dirBlock[baseOff + 36] = (byte)(isDir ? 1 : 0);
            // start
            BitConverter.GetBytes(start).CopyTo(dirBlock, baseOff + 37);
            // size
            BitConverter.GetBytes(size).CopyTo(dirBlock, baseOff + 41);
        }

        private int FindFreeDirIndex(byte[] dirBlock)
        {
            for (int i = 0; i < DIR_ENTRIES_PER_BLOCK; i++)
            {
                int baseOff = i * DIR_ENTRY_SIZE;
                bool empty = true;
                for (int j = 0; j < NAME_MAX; j++) if (dirBlock[baseOff + j] != 0) { empty = false; break; }
                if (empty) return i;
            }
            return -1;
        }

        private int FindEntryIndexUnderParent(byte[] dirBlock, int parentIdx, string name)
        {
            for (int i = 0; i < DIR_ENTRIES_PER_BLOCK; i++)
            {
                int baseOff = i * DIR_ENTRY_SIZE;
                uint p = BitConverter.ToUInt32(dirBlock, baseOff + 32);
                if (p != (uint)parentIdx) continue;
                string cur = ReadName(dirBlock, baseOff);
                if (cur == name) return i;
            }
            return -1;
        }

        private void ClearDirEntry(byte[] dirBlock, int idx)
        {
            int baseOff = idx * DIR_ENTRY_SIZE;
            for (int i = 0; i < DIR_ENTRY_SIZE; i++) dirBlock[baseOff + i] = 0;
        }

        private uint[] ReadFat(byte[] fatBlock)
        {
            uint[] fat = new uint[FAT_ENTRIES_PER_BLOCK];
            for (int i = 0; i < FAT_ENTRIES_PER_BLOCK; i++) fat[i] = BitConverter.ToUInt32(fatBlock, i * 4);
            return fat;
        }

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

        private void AllocateChain(uint[] fat, int[] allocated)
        {
            for (int i = 0; i < allocated.Length; i++)
            {
                fat[allocated[i]] = (i == allocated.Length - 1) ? FAT_EOC : (uint)allocated[i + 1];
            }
        }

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
    }
}
