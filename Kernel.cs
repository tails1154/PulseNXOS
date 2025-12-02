using System;
using System.Collections.Generic;
using System.Text;
using Sys = Cosmos.System;
using Cosmos.HAL.BlockDevice;
using testOS.FileSystem;
namespace testOS
{
    public class Kernel : Cosmos.System.Kernel
    {
        private BadFS2 badfs;
        private BlockDevice disk;

        protected override void BeforeRun()
        {
            Console.WriteLine("[ OK ] Boot");
            if (BlockDevice.Devices.Count == 0)
            {
                Console.WriteLine("[ERR] no disks");
                return;
            }

            disk = BlockDevice.Devices[0];
            badfs = new BadFS2(disk);

            if (badfs.Detect())
            {
                Console.WriteLine("[ OK ] BadFS2 detected");
            }
            else
            {
                Console.WriteLine("[ WARN ] No BadFS2. Type 'format' to create.");
            }
        }

        protected override void Run()
        {
            Console.Write("GoTailsOS> ");
            string line = Console.ReadLine();
            if (string.IsNullOrEmpty(line)) return;

            var parts = line.Split(' ', 2);
            var cmd = parts[0];

            try
            {
                switch (cmd)
                {
                    case "format":
                        badfs.Format();
                        Console.WriteLine("Formatted BadFS2.");
                        break;

                    case "ls":
                        var list = badfs.ListFiles();
                        if (list.Length == 0) Console.WriteLine("[empty]");
                        else foreach (var f in list) Console.WriteLine(f);
                        break;

                    case "write":
                        if (parts.Length < 2) { Console.WriteLine("usage: write name"); break; }
                        string name = parts[1];
                        Console.WriteLine("Enter text:");
                        string t = Console.ReadLine();
                        badfs.WriteFile(name, Encoding.UTF8.GetBytes(t));
                        Console.WriteLine("OK");
                        break;

                    case "read":
                        if (parts.Length < 2) { Console.WriteLine("usage: read name"); break; }
                        var data = badfs.ReadFile(parts[1]);
                        Console.WriteLine(Encoding.UTF8.GetString(data));
                        break;

                    case "rm":
                        if (parts.Length < 2) { Console.WriteLine("usage: rm name"); break; }
                        badfs.DeleteFile(parts[1]);
                        Console.WriteLine("deleted");
                        break;

                    default:
                        Console.WriteLine("commands: format ls write <name> read <name> rm <name>");
                        break;
                }
            }
            catch (System.Exception ex)
            {
                Console.WriteLine("ERR: " + ex.Message);
            }
        }
    }
}
