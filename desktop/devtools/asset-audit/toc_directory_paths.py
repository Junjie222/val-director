"""Original path metadata traversal. No chunk offsets or asset contents."""
INVALID=0xffffffff
def directory_paths(mount,dirs,files,strings):
    pending=[(0,mount)];seen=set()
    while pending:
        slot,parent=pending.pop()
        if slot in seen or slot>=len(dirs):raise ValueError('directory cycle/bounds')
        seen.add(slot);label,child,sibling,first_file=dirs[slot]
        current=parent if label==INVALID else parent.rstrip('/')+'/'+strings[label]+'/'
        if len(current)>4096:raise ValueError('path budget')
        if sibling!=INVALID:pending.append((sibling,parent))
        if child!=INVALID:pending.append((child,current))
        file_seen=set()
        while first_file!=INVALID:
            if first_file in file_seen or first_file>=len(files):raise ValueError('file cycle/bounds')
            file_seen.add(first_file);label,next_file,_unused_user_data=files[first_file]
            yield current.rstrip('/')+'/'+strings[label]
            first_file=next_file
