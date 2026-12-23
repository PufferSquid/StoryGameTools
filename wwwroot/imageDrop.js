window.imageDrop = {
    register: function (element, dotNetRef) {
        if (element.dataset.bound) return;
        element.dataset.bound = '1';

        const hasFiles = e => Array.from(e.dataTransfer?.types ?? []).includes('Files');

        element.addEventListener('dragenter', e => {
            if (!hasFiles(e)) return;
            e.preventDefault();
            e.stopPropagation();
            e.dataTransfer.effectAllowed = 'copy';
            e.dataTransfer.dropEffect = 'copy';
            element.classList.add('drag-over');
        }, true);

        element.addEventListener('dragleave', e => {
            if (!element.contains(e.relatedTarget))
                element.classList.remove('drag-over');
        }, true);

        element.addEventListener('dragover', e => {
            if (!hasFiles(e)) return;
            e.preventDefault();
            e.stopPropagation();
            e.dataTransfer.dropEffect = 'copy';
        }, true);

        element.addEventListener('drop', e => {
            if (!hasFiles(e)) return;
            e.preventDefault();
            e.stopPropagation();
            element.classList.remove('drag-over');
            const file = e.dataTransfer?.files?.[0];
            if (!file) {
                dotNetRef.invokeMethodAsync('OnImageDropFailed', 'No file was received. Use Choose PNG instead.');
                return;
            }
            if (!file.name.toLowerCase().endsWith('.png')) {
                dotNetRef.invokeMethodAsync('OnImageDropFailed', 'Choose a PNG image.');
                return;
            }
            if (file.size > 50 * 1024 * 1024) {
                dotNetRef.invokeMethodAsync('OnImageDropFailed', 'Images must be 50 MB or smaller.');
                return;
            }

            file.arrayBuffer().then(buffer => {
                dotNetRef.invokeMethodAsync('OnImageDropped', new Uint8Array(buffer), file.name);
            }).catch(() =>
                dotNetRef.invokeMethodAsync('OnImageDropFailed', 'Could not read the dropped image.'));
        }, true);
    }
};