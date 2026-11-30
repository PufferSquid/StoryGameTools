window.parserInterop = {
    registerDropZone: function (element, dotNetRef) {
        element.addEventListener('dragover', e => e.preventDefault());
        element.addEventListener('drop', e => {
            e.preventDefault();
            for (const file of Array.from(e.dataTransfer?.files ?? [])) {
                if (!file.name.endsWith('.txt')) continue;
                const reader = new FileReader();
                reader.onload = () => dotNetRef.invokeMethodAsync(
                    'OnFileDropped', file.name, reader.result);
                reader.readAsText(file);
            }
        });
    },

    registerBatchDropZone: function (element, dotNetRef, callbackName, allowDirectories) {
        element.addEventListener('dragover', e => e.preventDefault());
        element.addEventListener('drop', async e => {
            e.preventDefault();

            try {
                const files = [];
                for (const item of Array.from(e.dataTransfer?.items ?? [])) {
                    if (item.kind !== 'file') continue;

                    const entry = item.webkitGetAsEntry?.();
                    if (entry) {
                        if (entry.isDirectory && !allowDirectories) continue;
                        await collectEntryFiles(entry, files);
                    } else {
                        const file = item.getAsFile();
                        if (file) files.push(file);
                    }
                }

                const textFiles = files.filter(file => file.name.toLowerCase().endsWith('.txt'));
                const names = textFiles.map(file => file.name);
                const contents = await Promise.all(textFiles.map(file => file.text()));
                await dotNetRef.invokeMethodAsync(callbackName, names, contents);
            } catch (error) {
                await dotNetRef.invokeMethodAsync(
                    'OnDropError',
                    `Could not read the dropped files: ${error.message}`);
            }
        });
    }
};

async function collectEntryFiles(entry, files) {
    if (entry.isFile) {
        const file = await new Promise((resolve, reject) =>
            entry.file(resolve, reject));
        files.push(file);
        return;
    }

    if (!entry.isDirectory) return;

    const reader = entry.createReader();
    while (true) {
        const entries = await new Promise((resolve, reject) =>
            reader.readEntries(resolve, reject));
        if (entries.length === 0) break;
        await Promise.all(entries.map(child => collectEntryFiles(child, files)));
    }
}