// Copyright (c) Files Community
// Licensed under the MIT License.

using System.Diagnostics;

namespace Files.App.Linux.Services;

/// <summary>A printer known to CUPS.</summary>
public sealed record PrinterInfo(string Name, bool IsDefault);

/// <summary>Two-sided printing modes (CUPS "sides" option).</summary>
public enum PrintSides
{
	OneSided,
	LongEdge,
	ShortEdge,
}

/// <summary>What the print dialog asks for. Null fields use the printer's defaults.</summary>
public sealed record PrintOptions(
	string? Printer = null,
	int Copies = 1,
	string? PageRanges = null,
	bool Landscape = false,
	PrintSides Sides = PrintSides.OneSided,
	bool Grayscale = false,
	string? PaperSize = null,
	bool FitToPage = true,
	bool Collate = true,
	int PagesPerSheet = 1);

/// <summary>Prints files through CUPS (<c>lp</c>). Office documents are turned into PDF with LibreOffice first.</summary>
public static class PrintService
{
	/// <summary>Formats CUPS prints by itself.</summary>
	private static readonly HashSet<string> DirectExtensions = new(StringComparer.OrdinalIgnoreCase)
	{
		".pdf", ".ps", ".eps", ".txt", ".text", ".log", ".md", ".csv", ".tsv", ".ini", ".conf", ".json", ".xml", ".yaml", ".yml",
		".c", ".h", ".cs", ".cpp", ".py", ".js", ".ts", ".sh", ".html", ".htm",
		".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".pbm", ".pgm", ".ppm",
	};

	/// <summary>Formats LibreOffice can turn into PDF before printing.</summary>
	private static readonly HashSet<string> OfficeExtensions = new(StringComparer.OrdinalIgnoreCase)
	{
		".doc", ".docx", ".odt", ".rtf", ".xls", ".xlsx", ".ods", ".ppt", ".pptx", ".odp", ".odg", ".wpd", ".pages",
	};

	public static readonly string[] PaperSizes = ["A4", "Letter", "Legal", "A3", "A5", "B5"];

	public static readonly int[] PagesPerSheetChoices = [1, 2, 4, 6, 9, 16];

	/// <summary>True when the CUPS client (<c>lp</c>) is installed.</summary>
	public static bool IsAvailable => LauncherService.FindInPath("lp") is not null;

	private static string? Soffice => LauncherService.FindInPath("soffice") ?? LauncherService.FindInPath("libreoffice");

	/// <summary>True when the file can be printed (directly, or after converting it to PDF).</summary>
	public static bool CanPrint(string path)
	{
		if (Directory.Exists(path))
			return false;
		var ext = Path.GetExtension(path);
		return DirectExtensions.Contains(ext) || (OfficeExtensions.Contains(ext) && Soffice is not null);
	}

	/// <summary>Printers from <c>lpstat</c>; the system default comes first.</summary>
	public static IReadOnlyList<PrinterInfo> GetPrinters()
	{
		var names = (LauncherService.RunAndRead("lpstat", "-e") ?? string.Empty)
			.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		var defaultName = ParseDefault(LauncherService.RunAndRead("lpstat", "-d"));
		return names.Distinct()
			.Select(n => new PrinterInfo(n, n == defaultName))
			.OrderByDescending(p => p.IsDefault)
			.ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
			.ToList();
	}

	/// <summary>Reads the printer name from "system default destination: NAME".</summary>
	internal static string? ParseDefault(string? lpstatD)
	{
		if (string.IsNullOrWhiteSpace(lpstatD))
			return null;
		var colon = lpstatD.LastIndexOf(':');
		return colon < 0 || lpstatD.Contains("no system default", StringComparison.OrdinalIgnoreCase) ? null : lpstatD[(colon + 1)..].Trim();
	}

	/// <summary>The <c>lp</c> arguments for the given options (the files go last).</summary>
	internal static List<string> BuildArguments(IReadOnlyList<string> files, PrintOptions o)
	{
		var args = new List<string>();
		if (!string.IsNullOrWhiteSpace(o.Printer))
			args.AddRange(["-d", o.Printer]);
		if (o.Copies > 1)
			args.AddRange(["-n", o.Copies.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
		if (!string.IsNullOrWhiteSpace(o.PageRanges))
			args.AddRange(["-o", "page-ranges=" + o.PageRanges.Replace(" ", string.Empty)]);
		if (o.Landscape)
			args.AddRange(["-o", "landscape"]);
		args.AddRange(["-o", "sides=" + o.Sides switch
		{
			PrintSides.LongEdge => "two-sided-long-edge",
			PrintSides.ShortEdge => "two-sided-short-edge",
			_ => "one-sided",
		}]);
		if (o.Grayscale)
			args.AddRange(["-o", "print-color-mode=monochrome"]);
		if (!string.IsNullOrWhiteSpace(o.PaperSize))
			args.AddRange(["-o", "media=" + o.PaperSize]);
		if (o.FitToPage)
			args.AddRange(["-o", "fit-to-page"]);
		if (o.Copies > 1)
			args.AddRange(["-o", o.Collate ? "collate=true" : "collate=false"]);
		if (o.PagesPerSheet > 1)
			args.AddRange(["-o", "number-up=" + o.PagesPerSheet.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
		args.Add("--");
		args.AddRange(files);
		return args;
	}

	/// <summary>True when a page range is empty or looks like "1-3,5".</summary>
	public static bool IsValidPageRange(string? ranges)
	{
		if (string.IsNullOrWhiteSpace(ranges))
			return true;
		foreach (var part in ranges.Replace(" ", string.Empty).Split(','))
		{
			var bounds = part.Split('-');
			if (bounds.Length is < 1 or > 2 || bounds.Any(b => !int.TryParse(b, out var n) || n < 1))
				return false;
			if (bounds.Length == 2 && int.Parse(bounds[0]) > int.Parse(bounds[1]))
				return false;
		}
		return true;
	}

	/// <summary>Sends the files to the printer. Returns the CUPS job message(s).</summary>
	public static async Task<string> PrintAsync(IReadOnlyList<string> files, PrintOptions options, CancellationToken ct = default)
	{
		if (!IsAvailable)
			throw new InvalidOperationException("Printing needs CUPS. Install the \"cups-client\" package.");

		var temp = Path.Combine(Path.GetTempPath(), "files-print-" + Guid.NewGuid().ToString("N")[..8]);
		try
		{
			var printable = new List<string>();
			foreach (var file in files)
			{
				if (OfficeExtensions.Contains(Path.GetExtension(file)))
					printable.Add(await ConvertToPdfAsync(file, temp, ct));
				else
					printable.Add(file);
			}
			var (code, output, error) = await RunAsync("lp", BuildArguments(printable, options), ct);
			if (code != 0)
				throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? $"lp exited with code {code}." : error.Trim());
			return output.Trim();
		}
		finally
		{
			try
			{
				if (Directory.Exists(temp))
					Directory.Delete(temp, recursive: true);
			}
			catch
			{
			}
		}
	}

	private static async Task<string> ConvertToPdfAsync(string file, string outDir, CancellationToken ct)
	{
		var soffice = Soffice ?? throw new InvalidOperationException("Printing office documents needs LibreOffice.");
		Directory.CreateDirectory(outDir);
		var (code, _, error) = await RunAsync(soffice, ["--headless", "--convert-to", "pdf", "--outdir", outDir, file], ct);
		var pdf = Path.Combine(outDir, Path.GetFileNameWithoutExtension(file) + ".pdf");
		if (code != 0 || !File.Exists(pdf))
			throw new InvalidOperationException($"Couldn't prepare \"{Path.GetFileName(file)}\" for printing. {error}".Trim());
		return pdf;
	}

	internal static async Task<(int Code, string Output, string Error)> RunAsync(string exe, IReadOnlyList<string> args, CancellationToken ct)
	{
		var psi = new ProcessStartInfo(exe)
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};
		foreach (var a in args)
			psi.ArgumentList.Add(a);
		using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Couldn't start {exe}.");
		using var registration = ct.Register(() =>
		{
			try
			{
				process.Kill(entireProcessTree: true);
			}
			catch
			{
			}
		});
		var output = process.StandardOutput.ReadToEndAsync(ct);
		var error = process.StandardError.ReadToEndAsync(ct);
		await process.WaitForExitAsync(ct);
		return (process.ExitCode, await output, await error);
	}
}
