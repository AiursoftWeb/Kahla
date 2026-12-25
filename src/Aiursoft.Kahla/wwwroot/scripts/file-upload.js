import Uploader from './uploader.js';

function initFileUploads() {
    document.querySelectorAll('[data-file-upload]').forEach(component => {
        if (component.dataset.uploaderInitialized === 'true') {
            return;
        }
        component.dataset.uploaderInitialized = 'true';

        function getUploadText(key, defaultText) {
            const el = component.querySelector(`[data-upload-localization] span[data-key="${key}"]`);
            return el ? el.textContent : defaultText;
        }

        const fileInputEl = component.querySelector('input[type="file"]');
        const progressEl = component.querySelector('.progress');
        const progressbarEl = component.querySelector('.progress-bar');
        const addressInputEl = component.querySelector('input[name]');

        new Uploader({
            fileInput: $(fileInputEl),
            progress: $(progressEl),
            progressbar: $(progressbarEl),
            addressInput: $(addressInputEl),
            sizeInMb: Number(component.dataset.sizeInMb),
            validExtensions: (component.dataset.validExtensions || '').split(' ').filter(Boolean),
            uploadUrl: component.dataset.uploadUrl
        }).init({
            messages: {
                'default': getUploadText('default', 'Drag and drop a file here or click'),
                'replace': getUploadText('replace', 'Drag and drop or click to replace'),
                'remove': getUploadText('remove', 'Remove'),
                'error': getUploadText('error', 'Ooops, something wrong happended.')
            },
            error: {
                'fileSize': getUploadText('fileSize', 'The file size is too big ({{ value }} max).'),
                'minWidth': getUploadText('minWidth', 'The image width is too small ({{ value }}px min).'),
                'maxWidth': getUploadText('maxWidth', 'The image width is too big ({{ value }}px max).'),
                'minHeight': getUploadText('minHeight', 'The image height is too small ({{ value }}px min).'),
                'maxHeight': getUploadText('maxHeight', 'The image height is too big ({{ value }}px max).'),
                'imageFormat': getUploadText('imageFormat', 'The image format is not allowed ({{ value }} only).'),
                'fileExtension': getUploadText('fileExtension', 'The file is not allowed ({{ value }} only).')
            }
        });
    });
}

if (document.readyState === 'complete') {
    initFileUploads();
} else {
    window.addEventListener('load', initFileUploads);
}
