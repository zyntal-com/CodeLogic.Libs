"""Lists the quirks of ZHA Device Handlers for more.cjs:

    python -m venv <folder> && <folder>/bin/python -m pip install zha-quirks==2.5.1
    <folder>/bin/python CL.DeviceProtocols.Catalog/tools/zigbee/quirks.py <zha.json>

It asks the registry of the package, so it sees every quirk whatever its code looks like. zigpy, which it loads, is GPL-3.0: nothing of it is in the output.
"""
import json, sys, enum
import zhaquirks; zhaquirks.setup()
from zha.quirks import DEVICE_REGISTRY as R
def val(x):
    if isinstance(x,bool) or x is None or isinstance(x,(int,float,str)) and not isinstance(x,enum.Enum): return x
    if isinstance(x,enum.Enum): return int(x.value) if isinstance(x.value,int) else x.value
    if isinstance(x,type) and issubclass(x,enum.Enum): return {int(m.value):m.name for m in x}
    if callable(x): return 'fn'
    return None if 'Undefined' in type(x).__name__ else str(x)[:80]
out=[]
for mi,entries in R._registry.items():
    for q in entries:
        f=q.zha_device_factory; d=getattr(f,'quirk_definition',None); src=q.source
        clusters=[]
        for t in q.zigpy_transforms:
            c=getattr(t,'cluster',None)
            if c is not None and hasattr(c,'cluster_id'): clusters.append((t.__class__.__name__,c.__module__+'.'+c.__name__,int(c.cluster_id or 0),getattr(t,'endpoint_id',None)))
        rep=[t.device_cls for t in q.zigpy_transforms if hasattr(t,'device_cls')]
        attrs={}
        for t in q.zigpy_transforms:
            c=getattr(t,'cluster',None)
            dp=getattr(c,'dp_to_attribute',None)
            if dp: attrs.update({int(k):[val(getattr(m,'attribute_name',None) if not isinstance(m,list) else m[0].attribute_name), getattr(m if not isinstance(m,list) else m[0],'ep_attribute',None)] for k,m in dp.items()})
        out.append(dict(manufacturer=mi.manufacturer,model=mi.model,file=str(getattr(src,'file',None) or getattr(src,'path',None) or src or '').replace('\\','/').split('zhaquirks/')[-1][:120],name=[getattr(getattr(d,'friendly_name',None),'manufacturer',None),getattr(getattr(d,'friendly_name',None),'model',None)],
          cls=[c.__module__+'.'+c.__name__ for c in rep],doc=[(c.__doc__ or '').strip() for c in rep],clusters=clusters,dps=attrs,filters=len(q.device_match.filters),
          entities=[dict(kind=type(m).__name__,**{k:val(getattr(m,k)) for k in getattr(m,'__dataclass_fields__',{}) if val(getattr(m,k)) is not None}) for m in (d.entity_metadata if d else ())]))
print(len(out)); json.dump(out,open(sys.argv[1],'w'))
