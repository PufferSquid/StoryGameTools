window.imageDrop = {
    register: function (element, dotNetRef) {
        if (element.dataset.bound) return;
        element.dataset.bound = '1';

        const hasFiles = e => Array.from(e.dataTransfer?.types ?? []).includes('Files');

        element.addEventListener('dragenter', e => {
            if (!hasFiles(e)) return;
            e.preventDefault();
            e.stopPropagation();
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

            const reader = new FileReader();
            reader.onload = () => {
                const result = reader.result;
                if (typeof result !== 'string') {
                    dotNetRef.invokeMethodAsync('OnImageDropFailed', 'Could not read the dropped image.');
                    return;
                }
                dotNetRef.invokeMethodAsync('OnImageDropped', result.split(',')[1], file.name);
            };
            reader.onerror = () =>
                dotNetRef.invokeMethodAsync('OnImageDropFailed', 'Could not read the dropped image.');
            reader.readAsDataURL(file);
        }, true);
    }
};