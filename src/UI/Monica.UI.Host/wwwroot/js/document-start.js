// Let the interactive router own history. The SSR navigation listener can otherwise start a fetch
// for the same entry that a newly attached router is about to open as a different document.
Blazor.start({ ssr: { disableDomPreservation: true } });
