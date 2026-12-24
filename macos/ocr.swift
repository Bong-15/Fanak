import Foundation
import Vision

func request() -> VNRecognizeTextRequest {
    let request = VNRecognizeTextRequest()
    request.recognitionLevel = .accurate
    request.usesLanguageCorrection = true
    return request
}

// Corners as fractions of the image from its upper-left corner: upper left, upper right, lower right, lower left.
func quad(_ box: VNRectangleObservation) -> [Double] {
    [box.topLeft, box.topRight, box.bottomRight, box.bottomLeft].flatMap { [Double($0.x), 1 - Double($0.y)] }
}

func describe(_ line: VNRecognizedTextObservation) -> [String: Any]? {
    guard let candidate = line.topCandidates(1).first else { return nil }
    let words = candidate.string.split(whereSeparator: { $0.isWhitespace }).map { word -> [String: Any] in
        var entry: [String: Any] = ["text": String(word)]
        if let box = try? candidate.boundingBox(for: word.startIndex..<word.endIndex) { entry["quad"] = quad(box) }
        return entry
    }
    return words.isEmpty ? nil : ["text": candidate.string, "quad": quad(line), "words": words]
}

do {
    var args = Array(CommandLine.arguments.dropFirst())
    let wantsWords = args.first == "--words"
    if wantsWords { args.removeFirst() }
    let recognition = request()
    let languages = try recognition.supportedRecognitionLanguages()
    if args == ["--languages"] {
        let json = try JSONSerialization.data(withJSONObject: languages.sorted())
        FileHandle.standardOutput.write(json)
        exit(0)
    }
    guard !args.isEmpty else { throw NSError(domain: "Fanak", code: 1, userInfo: [NSLocalizedDescriptionKey: "인식할 이미지 파일을 지정하세요."]) }
    let preferred = args.count > 1 ? args[1].split(separator: ",").map(String.init) : ["ko-KR", "en-US"]
    let selected = preferred.compactMap { language in
        languages.first { $0.caseInsensitiveCompare(language) == .orderedSame } ??
        languages.first { $0.lowercased().hasPrefix(language.lowercased() + "-") }
    }
    if !selected.isEmpty { recognition.recognitionLanguages = selected }
    else if args.count > 1 { throw NSError(domain: "Fanak", code: 2, userInfo: [NSLocalizedDescriptionKey: "선택한 언어를 macOS OCR에서 사용할 수 없습니다."]) }
    let handler = VNImageRequestHandler(url: URL(fileURLWithPath: args[0]), options: [:])
    try handler.perform([recognition])
    if wantsWords {
        let json = try JSONSerialization.data(withJSONObject: (recognition.results ?? []).compactMap(describe))
        FileHandle.standardOutput.write(json)
        exit(0)
    }
    let lines = (recognition.results ?? []).compactMap { $0.topCandidates(1).first?.string }
    print(lines.joined(separator: "\n"))
} catch {
    FileHandle.standardError.write(Data("\(error.localizedDescription)\n".utf8))
    exit(1)
}
