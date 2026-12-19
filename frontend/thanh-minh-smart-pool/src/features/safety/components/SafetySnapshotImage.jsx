import { useEffect, useState } from 'react'
import { Image } from 'antd'
import apiClient from '../../../services/apiClient'
import { useAuthStore } from '../../auth/store/authStore'

// Local snapshots require the same Bearer authentication as the alert API.
// Tokens never appear in image URLs, browser history, or server access logs.
export default function SafetySnapshotImage({ src, ...props }) {
  const session = useAuthStore(state => state.session)
  const [loaded, setLoaded] = useState(null)
  const local = /^\/api\/alerts\/[\da-f-]+\/snapshots\/[\da-f-]+$/.test(src || '')
  useEffect(() => {
    if (!local || !src) return
    const controller = new AbortController()
    let objectUrl
    let retry
    const load = async () => {
      try {
        const response = await apiClient.get(src, { responseType: 'blob', signal: controller.signal })
        if (controller.signal.aborted) return
        objectUrl = URL.createObjectURL(response.data)
        setLoaded({ src, session, url: objectUrl })
      } catch {
        if (!controller.signal.aborted) retry = setTimeout(load, 1500)
      }
    }
    load()
    return () => {
      controller.abort()
      clearTimeout(retry)
      if (objectUrl) URL.revokeObjectURL(objectUrl)
    }
  }, [src, local, session])
  const url = local ? (loaded?.src === src && loaded.session === session ? loaded.url : undefined) : src
  return url ? <Image {...props} src={url} /> : null
}
