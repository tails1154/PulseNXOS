using System;
using System.Collections.Generic;
using System.Text;
using Sys = Cosmos.System;
using Cosmos.HAL.BlockDevice;
using testOS.FileSystem;

using Cosmos.System;
using Cosmos.HAL.BlockDevice;
using System.Text;
using testOS.FileSystem;

namespace testOS
{
    public class Kernel : Cosmos.System.Kernel
    {
        private BadFS badfs;
        private BlockDevice disk;

        protected override void BeforeRun()
        {
            Console.WriteLine("[ OK ] Booted");
            Console.WriteLine("[ ... ] Detecting disk...");

            if (BlockDevice.Devices.Count == 0)
            {
                Console.WriteLine("[ERR] No disks found!");
                return;
            }

            disk = BlockDevice.Devices[0];
            badfs = new BadFS(disk);

            Console.WriteLine("[ OK ] Disk 0 ready");

            if (badfs.Detect())
            {
                Console.WriteLine("[ OK ] BADFS detected");
                badfs.Mount();
            }
            else
            {
                Console.WriteLine("[ WARN ] No BADFS signature");
                Console.WriteLine("Type 'format' to create BADFS.");
            }
        }

        protected override void Run()
        {
            Console.Write("GoTailsOS> ");
            string input = Console.ReadLine();

            switch (input)
            {
                case "format":
                    Console.WriteLine("[ ... ] Formatting disk...");
                    badfs.Format();
                    Console.WriteLine("[ OK ] BADFS formatted");
                    break;

                case "write":
                    Console.WriteLine("Enter text to write:");
                    string text = Console.ReadLine();
                    badfs.WriteFile(Encoding.ASCII.GetBytes(text));
                    Console.WriteLine("[ OK ] File written");
                    break;

                case "read":
                    try
                    {
                        byte[] data = badfs.ReadFile();
                        string txt = Encoding.ASCII.GetString(data);
                        Console.WriteLine("File contents:");
                        Console.WriteLine(txt);
                    }
                    catch
                    {
                        Console.WriteLine("[ERR] Could not read file");
                    }
                    break;

                case "check":
                    Console.WriteLine(badfs.Detect() ? "BADFS detected" : "Not BADFS");
                    break;

                default:
                    Console.WriteLine("Unknown command");
                    break;
            }
        }
    }
}
