#!/usr/bin/env python3

import random

# Word pools
prefixes = [
    "Nova", "Vector", "Aurora", "Echo", "Flux", "Quantum", "Pulse",
    "Prism", "Spectra", "Orion", "Axis", "Vortex", "Beacon", "Nimbus",
    "Astra", "Pulse", "Cypher", "Vertex", "Omega", "Photon", "Solaris",
    "Nebula", "Hyper", "Meta"
]

cores = [
    "OS", "Core", "CoreOS", "System", "NX", "Zero", "Sphere"
]

def generate_names(count=50):
    names = set()

    while len(names) < count:
        p = random.choice(prefixes)
        c = random.choice(cores)

        # Combine into various forms
        form = random.choice([
            f"{p}{c}",
            f"{p}{c}",
            f"{p}-{c}",
        ])

        # Avoid starting with T or lowercase mistakes
        if not form.lower().startswith("t"):
            names.add(form)

    return sorted(names)

if __name__ == "__main__":
    names = generate_names(50)
    for name in names:
        print(name)
