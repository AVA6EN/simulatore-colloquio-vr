using System.Text;
using System.Text.RegularExpressions;
using InterviewHarness.Session;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace InterviewHarness.Web.Services;

/// <summary>
/// Testo del CV da un file caricato: .txt e .md letti come testo, .pdf con PdfPig (lato server).
/// Il file non viene salvato: si restituisce solo il testo, da rivedere prima del colloquio.
/// </summary>
public static partial class CvReader
{
    public const long MaxFileBytes = 5 * 1024 * 1024;

    public sealed record Result(string Text, int Characters, int MaxCharacters, bool TooLong, string? Warning);

    public static Result Read(string fileName, Stream content)
    {
        string extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        using var buffer = new MemoryStream();
        content.CopyTo(buffer);
        if (buffer.Length == 0) throw new ApiException(400, "Il file è vuoto.");
        if (buffer.Length > MaxFileBytes) throw new ApiException(400, "Il file supera 5 MB: carica un CV più leggero.");
        byte[] bytes = buffer.ToArray();

        string text = extension switch
        {
            ".txt" or ".md" => DecodeText(bytes),
            ".pdf" => ReadPdf(bytes),
            _ => throw new ApiException(400, "Formato non supportato: carica un file .pdf, .txt o .md."),
        };
        text = Normalize(text);
        if (text.Length == 0)
            throw new ApiException(400, extension == ".pdf"
                ? "Il PDF non contiene testo estraibile (probabilmente è una scansione o un'immagine): esporta il CV come PDF con testo oppure incollalo."
                : "Il file non contiene testo.");

        int max = SessionSetup.MaxCvLength;
        bool tooLong = text.Length > max;
        return new Result(text, text.Length, max, tooLong,
            tooLong ? $"Il CV ha {text.Length} caratteri, il massimo è {max}: accorcialo nell'anteprima prima di iniziare." : null);
    }

    private static string DecodeText(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('﻿');
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes); // file salvati con il Blocco note in ANSI
        }
    }

    /// <summary>True se i primi byte contengono l'intestazione %PDF (il tipo vero, non solo l'estensione).</summary>
    public static bool LooksLikePdf(ReadOnlySpan<byte> bytes)
    {
        var head = bytes[..Math.Min(bytes.Length, 1024)];
        return head.IndexOf("%PDF-"u8) >= 0;
    }

    /// <summary>Testo normalizzato di un PDF ("" se è una scansione senza testo); ApiException se è danneggiato o protetto.</summary>
    public static string ExtractPdf(byte[] bytes) => Normalize(ReadPdf(bytes));

    private static string ReadPdf(byte[] bytes)
    {
        try
        {
            using var document = PdfDocument.Open(bytes);
            var pages = document.GetPages().Select(page => ContentOrderTextExtractor.GetText(page));
            return string.Join("\n\n", pages);
        }
        catch (Exception ex) when (ex is not ApiException)
        {
            throw new ApiException(400, "Non riesco a leggere il PDF: il file è danneggiato o protetto da password.");
        }
    }

    [GeneratedRegex(@"[ \t ]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();

    public static string Normalize(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        text = string.Join("\n", text.Split('\n').Select(line => Spaces().Replace(line, " ").Trim()));
        return BlankLines().Replace(text, "\n\n").Trim();
    }
}
