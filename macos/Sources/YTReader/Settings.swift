import AppKit
import SwiftUI

/// Reading font for reports. Stored in UserDefaults via @AppStorage.
enum ReadingFont {
    static let familyKey = "fontFamily"
    static let sizeKey = "fontSize"
    static let defaultFamily = "System"
    static let defaultSize = 14.0
    static let sizeRange = 10.0...28.0

    /// Built-in choices first, then every installed font family.
    static let builtIn = ["System", "Serif", "Rounded", "Monospaced"]
    static let installed: [String] = NSFontManager.shared.availableFontFamilies
        .filter { !$0.hasPrefix(".") }
        .sorted()

    static func font(family: String, size: Double, scale: Double = 1, weight: Font.Weight = .regular) -> Font {
        let s = size * scale
        switch family {
        case "System": return .system(size: s, weight: weight)
        case "Serif": return .system(size: s, weight: weight, design: .serif)
        case "Rounded": return .system(size: s, weight: weight, design: .rounded)
        case "Monospaced": return .system(size: s, weight: weight, design: .monospaced)
        default: return .custom(family, size: s).weight(weight)
        }
    }
}

/// Short way to use the reading font in views.
struct Reading {
    let family: String
    let size: Double
    func callAsFunction(_ scale: Double = 1, _ weight: Font.Weight = .regular) -> Font {
        ReadingFont.font(family: family, size: size, scale: scale, weight: weight)
    }
}

struct SettingsView: View {
    @AppStorage(ReadingFont.familyKey) private var family = ReadingFont.defaultFamily
    @AppStorage(ReadingFont.sizeKey) private var size = ReadingFont.defaultSize

    var body: some View {
        Form {
            Section("Reading text") {
                Picker("Font", selection: $family) {
                    ForEach(ReadingFont.builtIn, id: \.self) { name in
                        Text(name).font(ReadingFont.font(family: name, size: 13)).tag(name)
                    }
                    Divider()
                    ForEach(ReadingFont.installed, id: \.self) { name in
                        Text(name).font(.custom(name, size: 13)).tag(name)
                    }
                }

                LabeledContent("Size") {
                    HStack {
                        Text("A").font(.system(size: 11))
                        Slider(value: Binding(get: { size }, set: { size = $0.rounded() }), in: ReadingFont.sizeRange)
                        Text("A").font(.system(size: 18))
                        Text("\(Int(size)) pt").monospacedDigit().frame(width: 44, alignment: .trailing)
                    }
                }
            }

            Section {
                let r = Reading(family: family, size: size)
                VStack(alignment: .leading, spacing: 6) {
                    Text("Neurons and layers").font(r(1.45, .bold))
                    Text("A neuron holds a number between 0 and 1. The brightest output neuron is the answer of the network.")
                        .font(r())
                        .lineSpacing(size * 0.25)
                }
                .padding(.vertical, 4)
            } header: {
                Text("Preview")
            } footer: {
                HStack {
                    Spacer()
                    Button("Reset to Default") {
                        family = ReadingFont.defaultFamily
                        size = ReadingFont.defaultSize
                    }
                    .disabled(family == ReadingFont.defaultFamily && size == ReadingFont.defaultSize)
                }
            }
        }
        .formStyle(.grouped)
        .frame(width: 460)
        .fixedSize(horizontal: false, vertical: true)
    }
}

/// View menu: Bigger / Smaller / Actual Size, like Safari.
struct TextSizeCommands: Commands {
    @AppStorage(ReadingFont.sizeKey) private var size = ReadingFont.defaultSize

    var body: some Commands {
        CommandGroup(before: .toolbar) {
            Button("Bigger Text") { size = min(size + 1, ReadingFont.sizeRange.upperBound) }
                .keyboardShortcut("+", modifiers: .command)
            Button("Smaller Text") { size = max(size - 1, ReadingFont.sizeRange.lowerBound) }
                .keyboardShortcut("-", modifiers: .command)
            Button("Actual Size") { size = ReadingFont.defaultSize }
                .keyboardShortcut("0", modifiers: .command)
            Divider()
        }
    }
}
