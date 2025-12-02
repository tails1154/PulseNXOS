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
        private BadFS3 fs;
        private BlockDevice disk;

        protected override void BeforeRun()
        {
            Console.WriteLine("[ OK ] Boot");
            if (BlockDevice.Devices.Count == 0) { Console.WriteLine("[ERR] no disks"); return; }
            disk = BlockDevice.Devices[0];
            fs = new BadFS3(disk);
            if (fs.Detect()) Console.WriteLine("[ OK ] BadFS3 detected");
            else Console.WriteLine("[ WARN ] No BadFS3 present. Type 'format' to create.");
        }

        protected override void Run()
        {
            Console.Write("GoTailsOS> ");
            var line = Console.ReadLine();
            if (string.IsNullOrEmpty(line)) return;
            var parts = line.Split(' ', 2);
            var cmd = parts[0];

            try
            {
                switch (cmd)
                {
                    case "format":
                        fs.Format();
                        Console.WriteLine("Formatted BadFS3.");
                        break;

                    case "mkdir":
                        if (parts.Length < 2) { Console.WriteLine("usage: mkdir \\a\\b"); break; }
                        fs.CreateDirectory(parts[1]);
                        Console.WriteLine("ok");
                        break;

                    case "ls":
                        var target = parts.Length > 1 ? parts[1] : "\\";
                        var listing = fs.ListDirectory(target);
                        if (listing.Length == 0) Console.WriteLine("[empty]");
                        else foreach (var l in listing) Console.WriteLine(l);
                        break;

                    case "write":
                        if (parts.Length < 2) { Console.WriteLine("usage: write \\dir\\file.txt"); break; }
                        Console.WriteLine("Enter text:");
                        var t = Console.ReadLine();
                        fs.WriteFile(parts[1], Encoding.UTF8.GetBytes(t));
                        Console.WriteLine("ok");
                        break;

                    case "read":
                        if (parts.Length < 2) { Console.WriteLine("usage: read \\dir\\file.txt"); break; }
                        var data = fs.ReadFile(parts[1]);
                        Console.WriteLine(Encoding.UTF8.GetString(data));
                        break;

                    case "rm":
                    case "rmdir":
                        if (parts.Length < 2) { Console.WriteLine("usage: rm \\path"); break; }
                        fs.Delete(parts[1]);
                        Console.WriteLine("ok");
                        break;

                    default:
                        Console.WriteLine("commands: format mkdir ls write read rm");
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
