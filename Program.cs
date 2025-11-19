using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using ScottPlot; // Paket: ScottPlot
   
class Program
{
    static async Task<int> Main(string[] args)
    {
        Console.WriteLine("Wertpapier-Portfolio Analyse mit AlphaVantage");

        string apiKey = Environment.GetEnvironmentVariable("ALPHAVANTAGE_API_KEY") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Console.Write("Bitte AlphaVantage API-Key eingeben (oder als Umgebung ALPHAVANTAGE_API_KEY setzen): ");
            apiKey = Console.ReadLine()!.Trim();
        }

        // Vordefinierte Auswahl von drei Wertpapieren
        var predefined = new[] { "MSFT", "AAPL", "GOOG" };
        Console.WriteLine("Verfügbare Wertpapiere:");
        for (int i = 0; i < predefined.Length; i++)
        {
            Console.WriteLine($"{i + 1}) {predefined[i]}");
        }
        Console.WriteLine("Wählen Sie eine oder mehrere Nummern durch Komma getrennt (z.B. 1,3) oder 'all' für alle:");
        var selectionInput = Console.ReadLine() ?? string.Empty;

        string[] tickers;
        if (selectionInput.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            tickers = predefined;
        }
        else
        {
            var chosen = new List<string>();
            var parts = selectionInput.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var p in parts)
            {
                if (int.TryParse(p, out var idx))
                {
                    if (idx >= 1 && idx <= predefined.Length)
                    {
                        var t = predefined[idx - 1].ToUpperInvariant();
                        if (!chosen.Contains(t)) chosen.Add(t);
                    }
                }
            }
            tickers = chosen.ToArray();
        }

        if (tickers.Length == 0)
        {
            Console.WriteLine("Es muss mindestens ein Wertpapier ausgewählt werden. Programm beendet.");
            return 1;
        }

        Console.Write("Startdatum (yyyy-MM-dd), leer = vor 180 Tagen: ");
        var startInput = Console.ReadLine();
        Console.Write("Enddatum (yyyy-MM-dd), leer = heute: ");
        var endInput = Console.ReadLine();

        DateTime endDate = string.IsNullOrWhiteSpace(endInput) ? DateTime.UtcNow.Date : DateTime.ParseExact(endInput, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        DateTime startDate = string.IsNullOrWhiteSpace(startInput) ? endDate.AddDays(-180) : DateTime.ParseExact(startInput, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        Console.WriteLine($"Zeitraum: {startDate:yyyy-MM-dd} bis {endDate:yyyy-MM-dd}");

        var client = new HttpClient();

        Dictionary<string, SortedDictionary<DateTime, double>> allSeries = null!;
        List<string> unavailable = null!;

        int attempts = 0;
        const int maxAttempts = 3;

        do
        {
            attempts++;
            (allSeries, unavailable) = await FetchSeriesAsync(tickers, client, apiKey, startDate, endDate);

            if (allSeries.Count > 0)
                break;

            Console.WriteLine("Keine verfügbaren Kursdaten für die ausgewählten Wertpapiere gefunden.");
            if (attempts >= maxAttempts)
            {
                Console.WriteLine("Maximale Anzahl Versuche erreicht. Programm beendet.");
                return 1;
            }

            Console.WriteLine("Möchten Sie stattdessen eigene Ticker eingeben? (j/n)");
            var ans = Console.ReadLine() ?? string.Empty;
            if (!ans.Trim().Equals("j", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Programm beendet.");
                return 1;
            }

            Console.WriteLine("Geben Sie Ticker durch Komma getrennt ein (z.B. IBM,TSLA,AAPL):");
            var manual = Console.ReadLine() ?? string.Empty;
            tickers = manual.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .Select(s => s.ToUpperInvariant())
                            .Distinct()
                            .ToArray();

            if (tickers.Length == 0)
            {
                Console.WriteLine("Keine Ticker eingegeben. Programm beendet.");
                return 1;
            }

            // kurze Wartezeit vor neuem Versuch
            await Task.Delay(500);

        } while (true);

        if (unavailable.Count > 0)
        {
            Console.WriteLine("Folgende Ticker konnten nicht abgerufen werden und werden übersprungen: " + string.Join(',', unavailable));
        }

        // Schnittmenge der Datenpunkte (gemeinsame Handelstage)
        var commonDates = allSeries.Values
            .Select(d => d.Keys)
            .Aggregate((IEnumerable<DateTime>?)null, (acc, keys) => acc == null ? keys : acc.Intersect(keys))
            ?.OrderBy(d => d)
            .ToArray() ?? Array.Empty<DateTime>();

        if (commonDates.Length == 0)
        {
            Console.WriteLine("Kein gemeinsamer Handelstag für die gewählten (verfügbaren) Wertpapiere im Zeitraum gefunden.");
            return 1;
        }

        // Nur Daten innerhalb Start/End und gemeinsame
        var dates = commonDates.Where(d => d >= startDate && d <= endDate).ToArray();
        if (dates.Length == 0)
        {
            Console.WriteLine("Keine gemeinsamen Daten im gewählten Zeitraum.");
            return 1;
        }

        // Berechne normalisierte Kurse (Start = 1) und Portfolio als gleichgewichteter Mittelwert
        var perTickerNormalized = new Dictionary<string, double[]>();
        foreach (var kv in allSeries)
        {
            var ticker = kv.Key;
            var series = kv.Value;
            var startPrice = series[dates.First()];
            var values = dates.Select(d => series[d] / startPrice).ToArray();
            perTickerNormalized[ticker] = values;
        }

        var portfolio = new double[dates.Length];
        for (int i = 0; i < dates.Length; i++)
        {
            portfolio[i] = perTickerNormalized.Values.Select(arr => arr[i]).Average();
        }

        // --- Neue Ausgabe: Renditen (einzeln + Portfolio) in Textform ---
        Console.WriteLine();
        Console.WriteLine("Rendite-Übersicht:");
        Console.WriteLine("-------------------");
        Console.WriteLine($"Zeitraum-Tage: { (dates.Last() - dates.First()).TotalDays + 1:0} Tage ({(dates.Last() - dates.First()).TotalDays / 365.25:0.###} Jahre)\n");

        // Tabelle Kopf
        Console.WriteLine("{0,-8} {1,12} {2,12} {3,12} {4,12}", "Ticker", "Start", "Ende", "Return", "CAGR");
        foreach (var kv in allSeries.OrderBy(k => k.Key))
        {
            var ticker = kv.Key;
            var series = kv.Value;
            var startPrice = series[dates.First()];
            var endPrice = series[dates.Last()];
            var totalReturn = (endPrice / startPrice) - 1.0;
            double years = Math.Max( (dates.Last() - dates.First()).TotalDays / 365.25, 1.0/365.25); // minimaler Zeitraum 1 Tag -> vermeidet div0
            var cagr = Math.Pow(endPrice / startPrice, 1.0 / years) - 1.0;

            Console.WriteLine("{0,-8} {1,12:N2} {2,12:N2} {3,11:P2} {4,11:P2}",
                ticker,
                startPrice,
                endPrice,
                totalReturn,
                cagr);
        }

        // Portfolio-Rendite
        var portfolioTotalReturn = portfolio.Last() - 1.0;
        double portfolioYears = Math.Max((dates.Last() - dates.First()).TotalDays / 365.25, 1.0/365.25);
        var portfolioCagr = Math.Pow(portfolio.Last(), 1.0 / portfolioYears) - 1.0;

        Console.WriteLine();
        Console.WriteLine("{0,-8} {1,12} {2,12} {3,12} {4,12}", "Portfolio", "", "", $"{portfolioTotalReturn:P2}", $"{portfolioCagr:P2}");
        Console.WriteLine();

        // CSV schreiben
        var timestamp = DateTime.Now.ToString("yyyyMMddHHmmss");
        var csvPath = Path.Combine(Directory.GetCurrentDirectory(), $"portfolio_data_{timestamp}.csv");
        using (var w = new StreamWriter(csvPath))
        {
            var header = "Date," + string.Join(',', perTickerNormalized.Keys) + ",Portfolio";
            w.WriteLine(header);
            for (int i = 0; i < dates.Length; i++)
            {
                var row = dates[i].ToString("yyyy-MM-dd") + "," + string.Join(',', perTickerNormalized.Keys.Select(t => perTickerNormalized[t][i].ToString(CultureInfo.InvariantCulture))) + "," + portfolio[i].ToString(CultureInfo.InvariantCulture);
                w.WriteLine(row);
            }
        }

        Console.WriteLine($"Daten in {csvPath} gespeichert.");

        // Chart zeichnen mit ScottPlot
        var plt = new ScottPlot.Plot(1200, 600);
        // Verwende Datum als X-Achse (OADate)
        var xsDates = dates.Select(d => d.ToOADate()).ToArray();
        foreach (var kv in perTickerNormalized)
        {
            var ys = kv.Value;
            plt.AddScatter(xsDates, ys, label: kv.Key);
        }
        // Portfolio hervorheben
        plt.AddScatter(xsDates, portfolio, color: System.Drawing.Color.Black, lineWidth: 3, label: "Portfolio");

        // X-Achse als Datum formatieren und Achsgrenzen setzen
        plt.XAxis.DateTimeFormat(true);
        if (xsDates.Length > 0)
            plt.SetAxisLimits(xMin: xsDates.First(), xMax: xsDates.Last());

        plt.Legend(enable: true);
        plt.Title("Normalisierte Wertentwicklung (Start = 1)");
        plt.YLabel("Relativer Wert");
        plt.XLabel("Datum");

        var imgPath = Path.Combine(Directory.GetCurrentDirectory(), $"portfolio_chart_{timestamp}.png");
        plt.SaveFig(imgPath);

        Console.WriteLine($"Chart gespeichert als {imgPath}");

        // Bild nach dem Erstellen automatisch öffnen
        ShowImage(imgPath);

        Console.WriteLine("Fertig.");
        return 0;
    }

    static async Task<(Dictionary<string, SortedDictionary<DateTime, double>> allSeries, List<string> unavailable)> FetchSeriesAsync(string[] tickers, HttpClient client, string apiKey, DateTime startDate, DateTime endDate)
    {
        var allSeries = new Dictionary<string, SortedDictionary<DateTime, double>>();
        var unavailable = new List<string>();

        foreach (var ticker in tickers)
        {
            Console.WriteLine($"Rufe Daten für {ticker} ab...");
            try
            {
                var url = $"https://www.alphavantage.co/query?function=TIME_SERIES_DAILY_ADJUSTED&symbol={ticker}&outputsize=full&apikey={apiKey}";
                using var resp = await client.GetAsync(url);
                resp.EnsureSuccessStatusCode();
                var json = await resp.Content.ReadAsStringAsync();

                using var doc = JsonDocument.Parse(json);

                // Prüfe auf typische Fehlerfelder von AlphaVantage
                if (doc.RootElement.TryGetProperty("Note", out var note))
                {
                    Console.WriteLine($"AlphaVantage Hinweis beim Abruf von {ticker}: {note.GetString()}");
                    Console.WriteLine("Versuche Fallback-Quelle (Stooq)...");
                    var fallback = await FetchFromStooqAsync(ticker, client, startDate, endDate);
                    if (fallback != null && fallback.Count > 0)
                    {
                        allSeries[ticker] = fallback;
                        continue;
                    }

                    Console.WriteLine("Ticker wird übersprungen. Versuchen Sie es später erneut oder reduzieren Sie die Anfragefrequenz.");
                    unavailable.Add(ticker);
                    continue;
                }
                if (doc.RootElement.TryGetProperty("Error Message", out var err))
                {
                    Console.WriteLine($"Fehler beim Ticker {ticker}: {err.GetString()}");
                    Console.WriteLine("Versuche Fallback-Quelle (Stooq)...");
                    var fallback = await FetchFromStooqAsync(ticker, client, startDate, endDate);
                    if (fallback != null && fallback.Count > 0)
                    {
                        allSeries[ticker] = fallback;
                        continue;
                    }

                    unavailable.Add(ticker);
                    continue;
                }

                // AlphaVantage verwendet "Time Series (Daily)" als Property
                if (!doc.RootElement.TryGetProperty("Time Series (Daily)", out var timeSeries))
                {
                    Console.WriteLine($"Zeitreihe für {ticker} nicht gefunden. Versuche Fallback-Quelle (Stooq)...");
                    var fallback = await FetchFromStooqAsync(ticker, client, startDate, endDate);
                    if (fallback != null && fallback.Count > 0)
                    {
                        allSeries[ticker] = fallback;
                        continue;
                    }

                    Console.WriteLine($"Antwort kurz: {json.Substring(0, Math.Min(200, json.Length))}...");
                    unavailable.Add(ticker);
                    continue;
                }

                var series = new SortedDictionary<DateTime, double>();

                foreach (var prop in timeSeries.EnumerateObject())
                {
                    if (DateTime.TryParseExact(prop.Name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    {
                        if (date < startDate || date > endDate) continue;
                        var closeValue = prop.Value.TryGetProperty("5. adjusted close", out var adjusted) ? adjusted.GetString() : null;
                        if (string.IsNullOrWhiteSpace(closeValue))
                            closeValue = prop.Value.GetProperty("4. close").GetString();

                        if (double.TryParse(closeValue, NumberStyles.Any, CultureInfo.InvariantCulture, out var price))
                        {
                            series[date] = price;
                        }
                    }
                }

                if (series.Count == 0)
                {
                    Console.WriteLine($"Keine Kurse im angegebenen Zeitraum für {ticker} gefunden. Versuche Fallback-Quelle (Stooq)...");
                    var fallback = await FetchFromStooqAsync(ticker, client, startDate, endDate);
                    if (fallback != null && fallback.Count > 0)
                    {
                        allSeries[ticker] = fallback;
                        continue;
                    }

                    unavailable.Add(ticker);
                    continue;
                }

                allSeries[ticker] = series;

                // AlphaVantage Free: 5 requests per minute -> Wartezeit einbauen
                await Task.Delay(15000);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Fehler beim Abrufen von {ticker}: {ex.Message}");
                Console.WriteLine("Versuche Fallback-Quelle (Stooq)...");
                try
                {
                    var fallback = await FetchFromStooqAsync(ticker, client, startDate, endDate);
                    if (fallback != null && fallback.Count > 0)
                    {
                        allSeries[ticker] = fallback;
                        continue;
                    }
                }
                catch { }

                unavailable.Add(ticker);
                // nicht abbrechen, mit den anderen weitermachen
            }
        }

        return (allSeries, unavailable);
    }

    static async Task<SortedDictionary<DateTime, double>?> FetchFromStooqAsync(string ticker, HttpClient client, DateTime startDate, DateTime endDate)
    {
        // Stooq uses lowercase symbol, for US tickers append .us
        var symbol = ticker;
        if (!symbol.Contains('.')) symbol = symbol + ".us";
        symbol = symbol.ToLowerInvariant();

        // d1/d2 format YYYYMMDD
        string d1 = startDate.ToString("yyyyMMdd");
        string d2 = endDate.ToString("yyyyMMdd");
        var url = $"https://stooq.pl/q/d/l/?s={symbol}&d1={d1}&d2={d2}&i=d";

        using var resp = await client.GetAsync(url);
        if (!resp.IsSuccessStatusCode) return null;
        var csv = await resp.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(csv)) return null;

        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length <= 1) return null; // nur Header

        var series = new SortedDictionary<DateTime, double>();
        // CSV header: Date,Open,High,Low,Close,Volume
        for (int i = 1; i < lines.Length; i++)
        {
            var parts = lines[i].Split(',');
            if (parts.Length < 5) continue;
            if (!DateTime.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                continue;
            if (date < startDate || date > endDate) continue;
            var closeStr = parts[4];
            if (double.TryParse(closeStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var close))
            {
                series[date] = close;
            }
        }

        return series.Count > 0 ? series : null;
    }

    static void ShowImage(string path)
    {
        try
        {
            // Try to open using the default associated app
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return;
        }
        catch
        {
            // Fallback per platform
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    Process.Start(new ProcessStartInfo("cmd", $"/c start \"\" \"{path}\"") { CreateNoWindow = true });
                }
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    Process.Start(new ProcessStartInfo("xdg-open", path) { UseShellExecute = false });
                }
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                {
                    Process.Start(new ProcessStartInfo("open", path) { UseShellExecute = false });
                }
                else
                {
                    Console.WriteLine("Automatisches Öffnen des Bildes wird auf diesem Betriebssystem nicht unterstützt.");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Bild konnte nicht automatisch geöffnet werden: {ex.Message}");
            }
        }
    }
}