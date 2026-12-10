// pdfinium-vision-ocr: reads the words in a picture with Apple's Vision framework, which every
// Mac has. PDFinium uses it where its bundled engine (ONNX Runtime) has no build: Intel Macs.
//
// Usage: pdfinium-vision-ocr picture.png
// Prints one word a line: left, top, right, bottom (pixels, from the picture's top-left), then
// the word, separated by tabs. Exits 2 for a picture it can't open, 1 when Vision fails.

import CoreGraphics
import Foundation
import ImageIO
import Vision

func fail(_ message: String, _ code: Int32) -> Never {
    FileHandle.standardError.write((message + "\n").data(using: .utf8)!)
    exit(code)
}

let arguments = CommandLine.arguments
guard arguments.count == 2 else { fail("usage: pdfinium-vision-ocr picture.png", 2) }
guard let source = CGImageSourceCreateWithURL(URL(fileURLWithPath: arguments[1]) as CFURL, nil),
      let picture = CGImageSourceCreateImageAtIndex(source, 0, nil) else {
    fail("can't open \(arguments[1])", 2)
}

let (width, height) = (Double(picture.width), Double(picture.height))
let request = VNRecognizeTextRequest()
request.recognitionLevel = .accurate
request.usesLanguageCorrection = true
do {
    try VNImageRequestHandler(cgImage: picture, options: [:]).perform([request])
} catch {
    fail("Vision couldn't read the picture: \(error)", 1)
}

var output = ""
for line in request.results ?? [] {
    guard let best = line.topCandidates(1).first else { continue }
    let text = best.string

    // Words are the runs between spaces, punctuation kept, each with its own box.
    var start = text.startIndex
    while start < text.endIndex {
        if text[start].isWhitespace {
            start = text.index(after: start)
            continue
        }

        var end = start
        while end < text.endIndex && !text[end].isWhitespace {
            end = text.index(after: end)
        }

        // Vision's boxes are fractions of the picture, from its bottom-left.
        if let found = try? best.boundingBox(for: start..<end) {
            let box = found.boundingBox
            output += String(format: "%.1f\t%.1f\t%.1f\t%.1f\t", box.minX * width, (1 - box.maxY) * height, box.maxX * width, (1 - box.minY) * height)
            output += String(text[start..<end]) + "\n"
        }

        start = end
    }
}

FileHandle.standardOutput.write(output.data(using: .utf8)!)
