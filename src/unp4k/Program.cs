using System;
using System.IO;
using System.Net.Http;
using unp4k.archive;

namespace unp4k
{
	class Program
	{
		static void Main(string[] args)
		{
			if (args.Length == 0) args = new[] { @"Data.p4k" };

			if (args.Length == 1) args = new[] { args[0], "*.*" };

			// Memory-mapped; entries are read straight from the map
			using (var pak = P4kArchive.Open(args[0]))
			{
				for (var index = 0; index < pak.Count; index++)
				{
					var entry = pak.GetEntry(index);
					var name = pak.GetName(index);

					try
					{
						var crypto = entry.IsEncrypted ? "Crypt" : "Plain";

						if (args[1].StartsWith("*.")) args[1] = args[1].Substring(1);                                                                                           // Enable *.ext format for extensions

						if (args[1] == ".*" ||                                                                                                                                  // Searching for everything
							args[1] == "*" ||                                                                                                                                   // Searching for everything
							name.ToLowerInvariant().Contains(args[1].ToLowerInvariant()) ||                                                                               // Searching for keywords / extensions
							(args[1].EndsWith("xml", StringComparison.InvariantCultureIgnoreCase) && name.EndsWith(".dcb", StringComparison.InvariantCultureIgnoreCase))) // Searching for XMLs - include game.dcb
						{
							// Archive paths use '\\'; use the platform's separator so folders are created on every OS
							var target = new FileInfo(name.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));

							if (!target.Directory.Exists) target.Directory.Create();

							if (!target.Exists)
							{
								Console.WriteLine($"{entry.MethodName} | {crypto} | {name}");

								using (Stream s = pak.Open(entry))
								using (FileStream fs = File.Create(target.FullName))
								{
									s.CopyTo(fs, 1 << 20);
								}
							}
						}
					}
					catch (Exception ex)
					{
						Console.WriteLine($"Exception while extracting {name}: {ex.Message}");

						try
						{
							using (var client = new HttpClient { })
							{
								// var server = "http://herald.holoxplor.local";
								var server = "https://herald.holoxplor.space";

								client.DefaultRequestHeaders.Add("client", "unp4k");

								using (var content = new MultipartFormDataContent("UPLOAD----"))
								{
									content.Add(new StringContent($"{ex.Message}\r\n\r\n{ex.StackTrace}"), "exception", name);

									using (var errorReport = client.PostAsync($"{server}/p4k/exception/{name}", content).Result)
									{
										if (errorReport.StatusCode == System.Net.HttpStatusCode.OK)
										{
											Console.WriteLine("This exception has been reported.");
										}
									}
								}
							}
						}
						catch (Exception)
						{
							Console.WriteLine("There was a problem whilst attempting to report this error.");
						}
					}
				}
			}
		}
	}
}
