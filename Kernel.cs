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
            Console.Write($"GoTailsOS: {currentDir}> ");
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
                        if (arg == null) { Console.WriteLine("usage: mkdir <dir>"); break; }

                        fs.CreateDirectory(ResolvePath(arg));
                        Console.WriteLine("ok");
                        break;

                    case "ls":
                        if (!diskAvailable)
                        {
                            Console.WriteLine("ERR: no disk / filesystem available");
                            break;
                        }
                        var target = arg != null ? ResolvePath(arg) : currentDir;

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
                        if (arg == null) { Console.WriteLine("usage: write <file>"); break; }

                        var writePath = ResolvePath(arg);

                        Console.WriteLine("Enter text:");
                        var t = Console.ReadLine() ?? "";
                        fs.WriteFile(writePath, Encoding.UTF8.GetBytes(t));
                        Console.WriteLine("ok");
                        break;

                    case "read":
                        if (!diskAvailable)
                        {
                            Console.WriteLine("ERR: no disk / filesystem available");
                            break;
                        }
                        if (arg == null) { Console.WriteLine("usage: read <file>"); break; }

                        try
                        {
                            var rp = ResolvePath(arg);
                            var data = fs.ReadFile(rp);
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
                        if (arg == null) { Console.WriteLine("usage: rm <path>"); break; }

                        fs.Delete(ResolvePath(arg));
                        Console.WriteLine("ok");
                        break;

                    case "cd":
                        if (!diskAvailable)
                        {
                            Console.WriteLine("ERR: no disk / filesystem available");
                            break;
                        }
                        if (arg == null) { Console.WriteLine("usage: cd <dir>"); break; }

                        try
                        {
                            var path = ResolvePath(arg);
                            int idx = fs.ResolvePathPublic(path);

                            if (idx < 0)
                            {
                                Console.WriteLine("ERR: not found");
                                break;
                            }
                            if (!fs.IsDirectory(idx))
                            {
                                Console.WriteLine("ERR: not a directory");
                                break;
                            }

                            currentDir = path;
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("ERR: " + ex.Message);
                        }
                        break;

                    case "pwd":
                        Console.WriteLine(currentDir);
                        break;
                    case "run":
                        if (!diskAvailable)
                        {
                            Console.WriteLine("ERR: no disk / filesystem available");
                            break;
                        }

                        if (arg == null)
                        {
                            Console.WriteLine("usage: run <file>");
                            break;
                        }

                        try
                        {
                            var filePath = ResolvePath(arg);
                            var exeData = fs.ReadFile(filePath);

                            Console.WriteLine($"[ RUN ] {filePath}");

                            // New signature: pass fs instance
                            testOS.Exec.BadExecLoader.RunExecutable(exeData, fs);

                            // Retrieve guest buffer output (from readfile / readkey opcodes)
                            var guestOut = testOS.Exec.BadExecLoader.GetGuestOutput();
                            if (!string.IsNullOrEmpty(guestOut))
                            {
                                Console.WriteLine();
                                Console.WriteLine("[ GUEST OUTPUT ]");
                                Console.WriteLine(guestOut);
                            }

                            Console.WriteLine("[ OK ] program finished");
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("ERR: " + ex.Message);
                        }
                        break;
                    case "edit":
                        if (arg == null) Console.WriteLine("usage: edit <file>");
                        else TextEditor.Run(fs, ResolvePath(arg));
                        break;

                    case "help":
                        Console.WriteLine("Available commands:");
                        Console.WriteLine("  help              - Show this help menu");
                        Console.WriteLine("  format            - Format disk with BadFS3");
                        Console.WriteLine("  mkdir <dir>       - Create directory");
                        Console.WriteLine("  ls [dir]          - List directory contents");
                        Console.WriteLine("  write <file>      - Write text to file");
                        Console.WriteLine("  read <file>       - Read file contents");
                        Console.WriteLine("  rm <path>         - Delete file or directory");
                        Console.WriteLine("  cd <dir>          - Change working directory");
                        Console.WriteLine("  pwd               - Show current directory");
                        Console.WriteLine("  run <file>        - Execute a BadExec (.bx) binary");
                        Console.WriteLine("  edit <file>       - Edit a file");
                        break;


                    default:
                        Console.WriteLine("Command not found. Type 'help' for help.");
                        break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERR: " + ex.Message);
            }
        }

    }
}
