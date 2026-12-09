// Formats instants in the browser's own time zone with Turkish conventions ("1 Ara 2026 14:32").
const formatter = new Intl.DateTimeFormat('tr-TR', { dateStyle: 'medium', timeStyle: 'short' });

export function formatLocal(isoStrings) {
    return isoStrings.map((iso) => {
        const date = new Date(iso);
        return Number.isNaN(date.getTime()) ? '—' : formatter.format(date);
    });
}
