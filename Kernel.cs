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
        private bool diskAvailable = false; // true when we have a disk
        private string currentDir = "/";
        private string ResolvePath(string input)
        {
            if (string.IsNullOrEmpty(input))
                return currentDir;

            // If absolute path, return directly
            if (input.StartsWith("/"))
                return input;

            // If relative, join with currentDir
            if (currentDir == "/")
                return "/" + input;

            return currentDir + "/" + input;
        }


        protected override void BeforeRun()
        {
            Console.WriteLine("[ OK ] Boot");

            if (BlockDevice.Devices == null || BlockDevice.Devices.Count == 0)
            {
                Console.WriteLine("[ERR] no disks");
                diskAvailable = false;
                fs = null;
                disk = null;
                return;
            }

            disk = BlockDevice.Devices[0];
            if (disk == null)
            {
                Console.WriteLine("[ERR] selected disk is null");
                diskAvailable = false;
                fs = null;
                return;
            }

            fs = new BadFS3(disk);
            diskAvailable = true;

            if (fs.Detect()) Console.WriteLine("[ OK ] BadFS3 detected");
            else Console.WriteLine("[ WARN ] No BadFS3 present. Type 'format' to create.");
        }

        protected override void Run()
        {
            Console.Write("GoTailsOS> ");
            var line = Console.ReadLine();
            if (string.IsNullOrWhiteSpace(line)) return;

            var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            var cmd = parts[0];
            var arg = parts.Length > 1 ? parts[1] : null;

            try
            {
                switch (cmd)
                {
                    case "format":
                        if (!diskAvailable)
                        {
                            Console.WriteLine("ERR: no disk available to format");
                            break;
                        }
                        fs.Format();
                        Console.WriteLine("Formatted BadFS3.");
                        break;

                    case "mkdir":
                        if (!diskAvailable)
                        {
                            Console.WriteLine("ERR: no disk / filesystem available");
                            break;
                        }
                        if (arg == null) { Console.WriteLine("usage: mkdir /a/b"); break; }
                        fs.CreateDirectory(arg);
                        Console.WriteLine("ok");
                        break;

                    case "ls":
                        if (!diskAvailable)
                        {
                            Console.WriteLine("ERR: no disk / filesystem available");
                            break;
                        }
                        var target = arg ?? "/";
                        try
                        {
                            var listing = fs.ListDirectory(target);
                            if (listing == null || listing.Length == 0) Console.WriteLine("[empty]");
                            else foreach (var l in listing) Console.WriteLine(l);
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("ERR: " + ex.Message);
                        }
                        break;

                    case "write":
                        if (!diskAvailable)
                        {
                            Console.WriteLine("ERR: no disk / filesystem available");
                            break;
                        }
                        if (arg == null) { Console.WriteLine("usage: write /dir/file.txt"); break; }
                        Console.WriteLine("Enter text:");
                        var t = Console.ReadLine() ?? "";
                        fs.WriteFile(arg, Encoding.UTF8.GetBytes(t));
                        Console.WriteLine("ok");
                        break;

                    case "read":
                        if (!diskAvailable)
                        {
                            Console.WriteLine("ERR: no disk / filesystem available");
                            break;
                        }
                        if (arg == null) { Console.WriteLine("usage: read /dir/file.txt"); break; }
                        try
                        {
                            var data = fs.ReadFile(arg);
                            Console.WriteLine(Encoding.UTF8.GetString(data));
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("ERR: " + ex.Message);
                        }
                        break;

                    case "rm":
                    case "rmdir":
                        if (!diskAvailable)
                        {
                            Console.WriteLine("ERR: no disk / filesystem available");
                            break;
                        }
                        if (arg == null) { Console.WriteLine("usage: rm /path"); break; }
                        fs.Delete(arg);
                        Console.WriteLine("ok");
                        break;

                    case "cd":
                        if (!diskAvailable)
                        {
                            Console.WriteLine("ERR: no disk / filesystem available");
                            break;
                        }
                        if (arg == null) { Console.WriteLine("usage: cd /path"); break; }

                        try
                        {
                            var path = ResolvePath(arg);
                            int idx = fs.ResolvePathPublic(path); // we'll expose this
                            if (idx < 0)
                            {
                                Console.WriteLine("ERR: not found");
                                break;
                            }

                            // Ensure it's a directory
                            if (!fs.IsDirectory(idx))
                            {
                                Console.WriteLine("ERR: not a directory");
                                break;
                            }

                            currentDir = path; // success!
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("ERR: " + ex.Message);
                        }
                        break;

                    case "pwd":
                        Console.WriteLine(currentDir);
                        break;

                    default:
                        Console.WriteLine("commands: format mkdir ls write read rm rmdir");
                        break;
                }
            }
            catch (Exception ex)
            {
                // catch any unexpected exception and print message
                Console.WriteLine("ERR: " + ex.Message);
            }
        }
    }
}
