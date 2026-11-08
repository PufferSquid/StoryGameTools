window.imageSlicerDrop = {
    register: function (element, dotNetRef) {
        if (element.dataset.bound) return;
        element.dataset.bound = '1';

        const hasFiles = event =>
            Array.from(event.dataTransfer?.types ?? []).includes('Files');

        element.addEventListener('dragenter', event => {
            if (!hasFiles(event)) return;
            event.preventDefault();
            event.stopPropagation();
            dotNetRef.invokeMethodAsync('OnImageDragStateChanged', true);
        }, true);

        element.addEventListener('dragleave', event => {
            if (!hasFiles(event) || element.contains(event.relatedTarget)) return;
            dotNetRef.invokeMethodAsync('OnImageDragStateChanged', false);
        }, true);

        element.addEventListener('dragover', event => {
            if (!hasFiles(event)) return;
            event.preventDefault();
            event.stopPropagation();
            event.dataTransfer.dropEffect = 'copy';
        }, true);

        element.addEventListener('drop', event => {
            if (!hasFiles(event)) return;
            event.preventDefault();
            event.stopPropagation();
            dotNetRef.invokeMethodAsync('OnImageDragStateChanged', false);

            const file = event.dataTransfer?.files?.[0];
            if (!file) {
                dotNetRef.invokeMethodAsync(
                    'OnImageDropFailed', 'No file was received. Use Add Image instead.');
                return;
            }

            if (!file.name.toLowerCase().endsWith('.png')) {
                dotNetRef.invokeMethodAsync('OnImageDropFailed', 'Choose a PNG image.');
                return;
            }

            if (file.size > 50 * 1024 * 1024) {
                dotNetRef.invokeMethodAsync(
                    'OnImageDropFailed', 'The selected image is larger than the 50 MB limit.');
                return;
            }

            const reader = new FileReader();
            reader.onload = () => {
                if (typeof reader.result !== 'string') {
                    dotNetRef.invokeMethodAsync(
                        'OnImageDropFailed', 'Could not read the dropped image.');
                    return;
                }

                dotNetRef.invokeMethodAsync(
                    'OnImageDropped', file.name, reader.result.split(',')[1]);
            };
            reader.onerror = () => dotNetRef.invokeMethodAsync(
                'OnImageDropFailed', 'Could not read the dropped image.');
            reader.readAsDataURL(file);
        }, true);
    }
};
