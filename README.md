# Story Tools \- Design Doc

A locally run Blazor Application running on .NET 9. Featuring modules that convert "creative" story content into a format usable by Ink [ink \- inkle's narrative scripting language](https://www.inklestudios.com/ink/).

Ink is a programming language for writers, and features for loops, functions, variables, ect… and it has integration with the Unity Engine.&nbsp;

# Core Features

- The tool is a single .exe hosting several modules, built to turn story/dialogue content into Ink files for Unity, and manage data relating to characters within a story, such as the icon PNGs of each character.  
- Each **project** is a self-contained folder (placeable anywhere, typically inside the Unity project) holding `project.json`, `characters.json`, an `images/` tree, and a `dialogueScripts/` folder of parsed `.txt` output.  
- Writers create plain-text dialogue scripts using a simple tag syntax (character name \+ colon, `#emotion` tags, `//` comments).  
- The **Parser** converts those scripts into Ink files, reformatting certain text to call ink functions or enable certain ink variables.  
- Every emotion the parser encounters is added to a **global emotions list** in `characters.json`, de-duplicated and snake\_cased automatically.  
- The **Character Manager** manages the store of emotions for each character, as well as PNG images associated with them. Emotion tags within the dialogue are used to indicate when and what character icon to display within the game engine.  
- The **Image Slicer** breaks large source images (e.g. sprite sheets) into per-cell PNGs based on a grid, skipping fully-transparent cells and already-sliced duplicates, and stores results into `images/imageStore/`.  
- A **Validator** checks every output Ink script and every character entry in one pass, flagging missing characters, missing emotions, or missing icons.  
- A **Script Preview** GUI steps through each dialogue script file, showing each line next to the correct character portrait for the emotion currently active.

---

## 1\. Project Structure & Data Format

The tool must support multiple story-game projects, each a collection of folders in one master folder (placed inside the Unity project, though the tool can function with it in any location).

Example project profile structure:

```
MyStory/
  project.json          project name, schema version, settings
  characters.json       the JSON containing characters, emotions and links to the pngs
  images/<character>/<emotion>.png
  images/imageStore/<image1>.png
  dialogueScripts/*.txt         output ink files generated from parser
```

&nbsp;

Example `characters.json` structure:

```json
{
  "global_emotions": {
		["happy", "sad", "neutral", "angry"]
  },
  "characters": {
    "sarah": {
      "displayName": "Sarah",
      "emotions": {
	    "default": "images/sarah/sarah_neutral.png",
        "neutral": "images/sarah/sarah_neutral.png",
        "happy": "images/sarah/sarah_happy.png",
        "angry": "images/sarah/sarah_angry.png",
        "sad": "images/sarah/sarah_sad.png"
      }
    },
    "mark": {
      "displayName": "Mark",
      "emotions": {
        "neutral": "images/mark/mark_neutral.png",
        "pissed": "images/mark/mark_angry.png"
      }
    }
  }
}
```

&nbsp;

## 2\. Features

1. Dialogue script to Ink parser.  
2. Character Manager \- GUI to interface with the characters.json and preview all a characters portraits and change all aspects of them.  
3. An image slicer that can take a large image and slice it into multiple pngs based on a grid (e.g. slice image into 2000px squares and make separate pngs where there's opaque pixels). These output images should be stored in a special "imageStore" folder in the images folder.  
4. Validator \- a single button that when pressed, validates a bunch of criteria in every output ink script and character in the json, returning any errors or missing characters/icons and the like.  
5. GUI to preview every output ink script, one file at a time with easy swapping to other files in the dialogueScripts folder. Should also display every characters visible portrait for each line their current emotion is known.
6. Two Rudimentary AI systems created as part of a college assignment. A topdown AI that determines how well an emotion tag fits with a given line (built into parser system). A bottom-up AI that scans through a dialogue file and predicts what emotion tags each line should have.

Example of the script preview feature:

```
<sarah_angry.png>
Sarah:
I'm angry.

<mark_surprised.png>
Mark:
Really? Why?
```

&nbsp;

## 3\. Character Manager

There should be a global list of emotions within the characters.json. This list should be able to be added to manually, OR the user can press a button within the parser to add all emotion tags within the parsed files, OR the user can press a button in the character manager that adds every single emotion tag in the output ink files folder (there should be a menu that pops up with a list of all unique emotion tags in all files that can be deselected to not have them added to the global emotions list).

The global emotions list must not contain duplicates and everything should be in snake case, with underscores between words (if multiple words are present in the emotion).

Not every character will have every emotion on that list, but the emotions a character doesn't have that are in the main list, should appear as empty slots to be filled in the GUI of the character. It should not be possible for a character to have an assigned emotion WITHOUT a png image along with it. Additionally, some emotions of a character will likely reference the same image file, and this is fine. The image files should also be automatically renamed to "charactername\_emotion" (all lowercase, and the same emotion the image is tied to). In cases where an image is tied to more than one emotion of a character, just rename the image to whatever the first emotion it's tied to is.

In the GUI, it should show a compact three column grid of cells on the left, each with the characters emotion name (which is editable) above the image it's tied to. On the right, should be another grid of cells containing all of the emotions in the main list (excluding the emotions the character already has images for). If the user drags an image into any of these cells, the emotion should be moved out of the right grid and into the left grid (note this does not remove the emotion from the global emotions list). The image should be copied over to the images/<character>/ folder (the original image should be left in the imageStore/ folder).

Below the Add Character button there should be a simple button which creates a modal to add a new emotion to the list of global emotions. There should also be an "are you sure" prompt when deleting a character.

Renaming the emotion to something else should have the original emotion retained in the global list of emotions IF the emotion is in any of the scripts or another character still uses the emotion. The renamed emotion should also be added to the list of global emotions.

Additionally, if the image dragged into a cell is actually an image that's already assigned to another emotion or character for whatever reason, then that image should be renamed to the emotion it's now assigned to (and moved to the correct character folder as well if needed). This is so that I can change what emotion an image is assigned to if I feel the current emotion doesn't fit the image.

If an assigned image cell is deleted, its global emotion should also be deleted (if not being used or in a dialogue script), and the image within the character image folder should be deleted (don't delete the image in the imageStore/ folder).

Additionally, in the story a "???:" is used for characters who don't have a name. The three ? followed by a colon should be treated as its own special character, which will always have a "blank" emotion unless specified via tag in the dialogue. The parser should not give "missing emotion" warnings for ???

&nbsp;

## 4\. Image Slicer

Should take an input field of a png image of any size. It should preview the image with a grid of cells overlayed across it that are each the size of the slices (2000px by 2000px by default). The slice size should be adjustable. Pressing a slice button should split create a brand new png for each cell that has any opaque pixels (cells that contain only transparent pixels should be ignored and not generate empty images).

All of these images should then be stored in a special "imageStore" folder, and they don't need special names. I'll then personally assign each image in the imageStore folder to an emotion myself.

The image slicer should also account for the slicing of sprite sheets that are continuously updated, and avoid saving images of sprites that already exist in the imageStore folder.

The .meta files of each png should be stored in a special meta/ folder within imageStore/ so as to not clutter up the explorer.

## 

## 5\. Dialogue Script Parser

### **Character change & emotion tags**

Change of character is signalled when the characters name, followed by a colon, is in the text. E.g.

```
Mike:
```

&nbsp;

And the emotion of the character (or the face icon) is signalled by a hashtag, followed by the emotion. E.g.

```
# happy
```

&nbsp;

Whenever a character change happens, there should ALWAYS be an emotion tag on the first line of dialogue. The parser should flag when this isn't the case, and use the word "default" as the emotion.

As an example:

```
Mike:
Boy, sure is hot today. # happy
```

&nbsp;

Gets converted to an Ink function above the text:

```
{ChangeCharacter("mike", "happy")}
Boy, sure is hot today.
```

&nbsp;

If no emotion tag exists:

```
Mike:
Boy, sure is hot today.
```

&nbsp;

It gets converted to this (and parser throws a warning message):

```
{ChangeCharacter("mike", "default")}
Boy, sure is hot today.
```

Multi-word emotions & ignored tags

When there's more than one word to an emotion, e.g. "very happy", add an underscore in between them "very\_happy". If there's already an underscore then it's fine.

If there's the word "action:" at the start of the tag, the parser should ignore it and not treat it as an emotion. Similarly, if the parser comes across a tag that contains all caps text, e.g. `# THIS CHARACTER IS THINKING X` then the parser should ignore that tag as well.

### **Lowercase & comments**

As a sidenote \- all emotions and character names should be treated as lowercase in the parser.

As another sidenote \- every emotion will be stored in a big JSON file within the Unity project (external to the parser), looking something like the structure in the Project Structure & Data Format section above. All emotions and character names and syntax generally that's in the input text file, should be treated as lowercase. The parser should also ignore any text that comes after a // as this is just a text comment not meant to be seen. These comments should not be included in the output text, and in cases where there is a comment after a tag on the same line, the comment should be ignored and the tag still used.

### **Timed expression swaps**

There could be a timer that starts when certain text begins, and when it ends, the characters expression changes.

E.g.

```
[       Smiling     ] [          Frowning          ]
"Yeah...! That's... wait no. That's a bad a idea."
```

So the character would smile for two seconds, then switch to frowning until the next line of dialogue is played.

This would give the effect that the characters are more animated. It's still not like they're actually animated frame by frame, but the point is that the expressions are changing outside of the players control (so it kind of feels like they're animated).

Syntax:

```
# happy, 5, sad
```

happy=first face, 5=number of seconds happy is presented, sad=second face

As an example:

```
Mike:
Yo!  # happy
I like cheese.
Yeah...! That's... wait no. That's a bad a idea. # happy, 5, sad
```

In Ink:

```
{ChangeCharacter("mike", "default")}
Yo!
I like cheese.
{Swap("mike", "happy", 5, "sad")}   (note: parser should remember who the current character is, and insert mike into the function)
Yeah...! That's... wait no. That's a bad a idea.
```

Alternate syntax for three face swaps:

```
# happy, 3, angry, 4, sad
```

Same as before (numbers in the function are positioned between expressions to make it easier for me to remember)

In Ink:

```
{Swap2("mike", "happy", 3, "angry", 4, "sad")}
```

### **Auto-advance**

Dialogue should be able to auto advance without player input. This is signalled by:

```
# auto start
Mike:
Ha Ha.
Nice joke.
# auto stop
```

This can just switch a global Ink bool called "autoAdvance".

In Ink:

```
~autoAdvance = true
{ChangeCharacter("mike", "default")}
Ha Ha.
Nice joke.
~autoAdvance = false
```

(Note: "auto start" shouldn't be stored as a global emotion by the parser\!)

&nbsp;



## 5\. Script Preview

The script preview should pull from the dialogue scripts in the output folder, and parse Ink syntax. There should be a toggleable mini sidebar that displays every file, and every Ink knot within those files as sub items. 

### Main preview behaviour
- The main preview should only show dialogue within a single knot at a time.
- There should be two modes. One where dialogue (and icons) in the knot, are displayed all at once. The other mode has dialogue only progress when a continue button is pressed (Swapping icons should start from the first image when initially displayed).
- Dialogue lines should strip out any comments (anything after a # or //).
- Each time there is an Ink choice in the dialogue, clicking the choice option should take you to that branching knot.
- Every single line that has a {ChangeCharacter} function above it, should have a small image of that characters icon directly above the text, with a slight space between each change of character. The characters.json should be used to find which image to use.
- Every line that has a {{Swap}} function above it, should similarly have the characters icon above it. However, the image should swap between all of the images within the function on a loop, and the durations between swaps should be the values within the Swap function in seconds as well. The final emotion in the swap sequence should be displayed for a fixed 3 seconds. E.g. {Swap(Dan, happy, 2, sad,)} would result in the preview icon changing as follows: "dan_happy.png" -> wait 2 seconds, "dan_sad.png" -> wait 3 seconds -> repeat
- {Swap2} function should work exactly the same as {Swap}, except there's one extra icon to display.
- Above each line (but below the image), should display the character name, emotion, and any #action: tags
























