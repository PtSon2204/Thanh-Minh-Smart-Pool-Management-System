// Node's reporter carries the real expanded test name and declaration location.
export default async function* report(events) {
  for await (const {type,data} of events) {
    if (['test:pass','test:fail'].includes(type))
      yield JSON.stringify({type,name:data.name,file:data.file,line:data.line,column:data.column,
        skipped: data.skip || null, duration_ms:data.details?.duration_ms,
        error:data.details?.error?.message || null})+'\n';
  }
}
