using System;
using System.Collections.Generic;
using System.Text;
using Sys = Cosmos.System;
using Cosmos.HAL.BlockDevice;
using testOS.FileSystem;

namespace testOS.Exec
{
    public static class BadExecLoader
    {
        private const uint Magic = 0x45584542; // 'BEXE' little-endian

        public static bool RunExecutable(byte[] data)
        {
            if (data.Length < 16)
                throw new Exception("Invalid executable: too small");

            uint magic = BitConverter.ToUInt32(data, 0);
            if (magic != Magic)
                throw new Exception("Invalid executable: bad magic");

            byte version = data[4];
            if (version != 1)
                throw new Exception("Unsupported version");

            uint codeLen = BitConverter.ToUInt32(data, 6);
            if (codeLen == 0)
                throw new Exception("Executable has no code");

            if (16 + codeLen > data.Length)
                throw new Exception("Truncated executable");

            // Extract code
            byte[] code = new byte[codeLen];
            Array.Copy(data, 16, code, 0, codeLen);

            // EXECUTE IT
            return ExecuteBytecode(code);
        }

        private static bool ExecuteBytecode(byte[] code)
        {
            // This is your "VM"
            // Super tiny, example instructions:
            //
            // 0x01 = print char
            // 0x02 = print string until 0x00
            // 0xFF = exit
            // 0xF4 = NOOP (yo alt F4)
            //

            int ip = 0;
            while (ip < code.Length)
            {
                byte op = code[ip++];
                switch (op)
                {
                    case 0x01:
                        Console.Write((char)code[ip++]);
                        break;

                    case 0x02:
                        while (code[ip] != 0x00)
                            Console.Write((char)code[ip++]);
                        ip++; // skip terminator
                        break;

                    case 0xFF:
                        return true;
                    case 0xF4:
                        break;

                    default:
                        throw new Exception($"Unknown opcode: {op:X2}");
                }
            }

            return true;
        }
    }
}
