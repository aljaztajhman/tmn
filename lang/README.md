# Translating TMN

A language is one text file in this folder, named by its two-letter code, such as `de.txt`. TMN finds it by itself.

1. `.\tools\Texts.ps1 de -New` writes `lang\de.txt` with every text in it.
2. Put the language's own name in the first line: `name: Deutsch`.
3. Write the translation behind each `>`. What you leave empty stays English, so you can stop and go on whenever you like.
4. `.\build.ps1` puts it into `bin\TMN.exe`. Choose it in the settings. English is what TMN starts with.

`{0}` and `{1}` are places for a number or a name. They may change order, but each has to stay.
`day|days` lists the forms a word has with a number: `Tag|Tage` in German, `dan|dneva|dnevi|dni` in Slovene. The rule for which form goes with which number is in `Forms` in `src/L.cs`.
Names of programs can't be inflected, so choose a sentence that works without it.

`.\tools\Texts.ps1 de` lists what is missing after the texts in TMN have changed.
